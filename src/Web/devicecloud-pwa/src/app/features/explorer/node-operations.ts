import { Injectable, inject } from '@angular/core';
import { AuthService } from '../../core/auth/auth.service';
import { firstValueFrom, map } from 'rxjs';
import { ApiError, toApiError } from '../../core/http/api-error';
import { ErrorNotifier } from '../../core/http/error-notifier';
import { describeError } from '../../core/http/error-messages';
import { NoticeService } from '../../core/notice/notice.service';
import { NodeApi, NodeChild } from '../../shared/api/node-api';
import { AppDialogs, ConfirmData } from '../../shared/ui/app-dialogs';
import { FolderDestination, FolderPicker, FolderPickerData } from '../../shared/ui/folder-picker';
import { formatBytes } from '../../shared/ui/format';
import { NameDialog, NameDialogData } from './name-dialog';
import { OperationResult, ResultsDialog, ResultsData } from './results-dialog';

/** Where the elements an operation acts on are. */
export interface SourceFolder {
  readonly folderId: string;
  readonly spaceId: string;
}

/** Permission requests on their way at a time before offering destinations. */
const PARALLEL = 4;

/** Errors of a name, shown next to the field instead of closing the dialog. */
const NAME_ERRORS = ['name_conflict', 'invalid_name'];

/** Changes to the tree from the explorer. Each resolves with whether the folder on screen must be reloaded. */
@Injectable({ providedIn: 'root' })
export class NodeOperations {
  private readonly api = inject(NodeApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly notices = inject(NoticeService);
  private readonly errors = inject(ErrorNotifier);
  private readonly auth = inject(AuthService);

  createFolder(parentId: string): Promise<boolean> {
    return this.askName({
      title: $localize`Nueva carpeta`,
      confirmLabel: $localize`Crear`,
      initial: '',
      save: async (name) => {
        await firstValueFrom(this.api.createFolder(parentId, name));
        this.notices.show($localize`Carpeta «${name}:name:» creada`);
      },
    });
  }

  rename(item: NodeChild): Promise<boolean> {
    return this.askName({
      title: $localize`Renombrar «${item.name}:name:»`,
      confirmLabel: $localize`Renombrar`,
      initial: item.name,
      save: async (name) => {
        if (name === item.name) return;
        await firstValueFrom(this.api.update(item.id, { name }));
        this.notices.show($localize`Ahora se llama «${name}:name:»`);
      },
    });
  }

  /** Asks first, then one request per element; what was done is not undone if a later one fails. */
  async trash(items: readonly NodeChild[]): Promise<boolean> {
    const what =
      items.length === 1
        ? $localize`«${items[0].name}:name:» se enviará a la papelera con todo su contenido`
        : $localize`${items.length}:count: elementos se enviarán a la papelera con todo su contenido`;
    const confirmed = await this.dialogs.confirm({
      title: $localize`¿Enviar a la papelera?`,
      message: what,
      confirmLabel: $localize`Enviar a la papelera`,
    });
    if (!confirmed) return false;
    const gone = this.sessionGone();
    const results: OperationResult[] = [];
    for (const item of items) {
      try {
        await firstValueFrom(this.api.trash(item.id));
        results.push({ name: item.name, ok: true, message: $localize`En la papelera` });
      } catch (error) {
        results.push({ name: item.name, ok: false, message: describeError(toApiError(error)).text });
      }
      if (gone()) return false;
    }
    await this.report($localize`Enviar a la papelera`, results, $localize`«${items[0].name}:name:» está en la papelera`);
    return true;
  }

  /** `stillThere` says whether the folder the items were chosen in is still on screen. */
  async moveWithPicker(items: readonly NodeChild[], source: SourceFolder, stillThere: () => boolean = () => true): Promise<boolean> {
    // Another Space needs `delete` on everything moved (Q87), and a Device folder never leaves its own.
    const otherSpaces = !items.some((item) => item.kind === 'deviceroot') && (await this.canDeleteAll(items));
    // The check took a while: the picker would open over another screen.
    if (!stillThere()) return false;
    const moved = new Set(items.map((item) => item.id));
    const data: FolderPickerData = {
      title:
        items.length === 1
          ? $localize`Mover «${items[0].name}:name:» a…`
          : $localize`Mover ${items.length}:count: elementos a…`,
      confirmLabel: $localize`Mover aquí`,
      disabledId: source.folderId,
      offers: (folder) =>
        !moved.has(folder.nodeId) &&
        (folder.spaceId === source.spaceId || (otherSpaces && folder.kind !== 'deviceroot')),
    };
    const destination = await this.dialogs.open<FolderDestination, FolderPickerData>(FolderPicker, {
      data,
      labelledBy: 'folder-picker-title',
    });
    return destination ? this.move(items, source, destination) : false;
  }

  async move(items: readonly NodeChild[], source: SourceFolder, destination: FolderDestination): Promise<boolean> {
    const crossSpace = destination.spaceId !== source.spaceId;
    if (crossSpace) {
      const accepted = await this.dialogs.confirm({
        title: $localize`¿Mover a otro Espacio?`,
        message: $localize`Se moverá a otro Espacio: cambian su cuota, su política de versionado y quién tiene acceso`,
        confirmLabel: $localize`Mover`,
      });
      if (!accepted) return false;
    }
    const gone = this.sessionGone();
    const results: OperationResult[] = [];
    let sent = false;
    for (const item of items) {
      try {
        const done = await this.dialogs.sendWithConfirmation(
          (confirm) =>
            this.api
              .update(item.id, { parentId: destination.nodeId, ...(confirm ? { confirm } : {}) })
              .pipe(map(() => true)),
          (error) => affected(item.name, error),
        );
        sent ||= done === true;
        results.push({ name: item.name, ok: done === true, message: done ? $localize`Movido` : $localize`No se ha movido` });
      } catch (error) {
        sent = true;
        results.push({ name: item.name, ok: false, message: moveError(toApiError(error), crossSpace) });
      }
      if (gone()) return false;
    }
    // Refused at the only confirmation: nothing happened and there is nothing to say.
    if (!sent) return false;
    await this.report(
      $localize`Mover`,
      results,
      $localize`Se ha movido «${items[0].name}:name:» a «${destination.name}:destination:»`,
    );
    return true;
  }

  /** True once the Session in which an operation started is over: nothing more is sent or shown. */
  private sessionGone(): () => boolean {
    const person = this.auth.user()?.id;
    return () => this.auth.user()?.id !== person;
  }

  private async askName(data: Omit<NameDialogData, 'save'> & { save: (name: string) => Promise<void> }): Promise<boolean> {
    const save = async (name: string): Promise<string | null> => {
      try {
        await data.save(name);
      } catch (error) {
        const apiError = toApiError(error);
        if (NAME_ERRORS.includes(apiError.code ?? '')) return describeError(apiError).text;
        // Anything else closes the dialog; the folder is reloaded to show how things are.
        this.errors.notify(error);
      }
      return null;
    };
    const done = await this.dialogs.open<boolean, NameDialogData>(NameDialog, {
      data: { ...data, save },
      labelledBy: 'name-dialog-title',
    });
    return done === true;
  }

  /** The notice for one element, a dialog with the result of each for several. */
  private async report(title: string, results: readonly OperationResult[], success: string): Promise<void> {
    if (results.length === 1) {
      const [{ ok, message }] = results;
      this.notices.show(ok ? success : message, ok ? 'polite' : 'assertive');
      return;
    }
    await this.dialogs.open<void, ResultsData>(ResultsDialog, { data: { title, results }, labelledBy: 'results-title' });
  }

  private async canDeleteAll(items: readonly NodeChild[]): Promise<boolean> {
    const pending = [...items];
    let all = true;
    const worker = async () => {
      for (let item = pending.shift(); item && all; item = pending.shift()) {
        try {
          const { actions } = await firstValueFrom(this.api.myPermissions(item.id));
          all &&= actions.includes('delete');
        } catch {
          all = false;
        }
      }
    };
    await Promise.all(Array.from({ length: Math.min(PARALLEL, items.length) }, worker));
    return all;
  }
}

function affected(name: string, { affectedVersions = 0, affectedTrashedNodes = 0 }: ApiError): ConfirmData {
  const versions =
    affectedVersions === 1 ? $localize`1 Versión anterior` : $localize`${affectedVersions}:count: Versiones anteriores`;
  const trashed =
    affectedTrashedNodes === 1
      ? $localize`1 elemento de la papelera`
      : $localize`${affectedTrashedNodes}:count: elementos de la papelera`;
  const message =
    affectedVersions && affectedTrashedNodes
      ? $localize`Afecta a ${versions}:versions: y a ${trashed}:trashed:.`
      : affectedVersions
        ? $localize`Afecta a ${versions}:versions:.`
        : affectedTrashedNodes
          ? $localize`Afecta a ${trashed}:trashed:.`
          : $localize`Hay que confirmar la operación.`;
  return { title: $localize`¿Mover «${name}:name:»?`, message, confirmLabel: $localize`Mover igualmente` };
}

/** pwa.md section 4: a move has its own texts for the denial and for the lack of room. */
function moveError(error: ApiError, crossSpace: boolean): string {
  if (crossSpace && error.code === 'node_action_denied') {
    return $localize`No tienes permiso para sacar este contenido de su Espacio`;
  }
  if (error.code === 'quota_exceeded') {
    const missing = Math.max(0, ...(error.quota ?? []).map((q) => q.missingBytes ?? 0));
    return missing > 0
      ? $localize`No cabe en el Espacio destino: faltan ${formatBytes(missing)}:size:`
      : $localize`No cabe en el Espacio destino`;
  }
  return describeError(error).text;
}
