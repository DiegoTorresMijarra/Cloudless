import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { Connection, ConnectionsApi } from '../../shared/api/connections-api';
import { NodeApi } from '../../shared/api/node-api';
import {
  GrantScope,
  checkGrantable,
  scopeOfGrant,
  scopeRejection,
  sendableFolderIds,
} from '../../shared/grants/grant-scope';
import { CurrentGrant } from '../../shared/grants/current-grant';
import { ScopeEditor } from '../../shared/grants/scope-editor';
import { FormError } from '../../shared/ui/form-error';

export interface EditConnectionData {
  readonly connection: Connection;
  readonly name: string;
  /** Called on a `412`: the list behind has to be read again however the dialog is closed. */
  readonly conflicted: () => void;
}

/** `saved`: the list has to be read again; `gone`: the connection no longer exists. */
export type EditConnectionResult = 'saved' | 'gone';

/** Scope of a connection (pwa.md section 16.4). A dialog, so that the end of the Session closes it. */
@Component({
  selector: 'app-edit-connection-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CurrentGrant, ScopeEditor, FormError],
  template: `
    <div class="dc-dialog">
      <h2 id="edit-connection-title" class="break-all">
        <ng-container i18n>Editar la conexión de {{ data.name }}</ng-container>
      </h2>
      <dc-scope-editor
        class="mt-4 block"
        [value]="selection()"
        (valueChange)="choose($event)"
        [previous]="previous()"
        [canPick]="true"
        [foldersError]="foldersError()"
        [actionsError]="actionsError()"
      />
      <div class="mt-3" data-testid="connection-error">
        <app-form-error [message]="error()" />
      </div>
      @if (stale()) {
        <dc-current-grant class="mt-3" data-testid="connection-current-grant" [grant]="previous()" [chosen]="selection()" [headingLevel]="3" />
      }
      <div class="mt-6 flex flex-wrap justify-end gap-3">
        <button i18n type="button" class="dc-button dc-button-secondary" (click)="cancel()">Cancelar</button>
        <button i18n type="button" class="dc-button dc-button-primary" data-testid="connection-save" [disabled]="!canSave()" (click)="save()">
          Guardar
        </button>
      </div>
    </div>
  `,
})
export class EditConnectionDialog implements OnInit {
  protected readonly data = inject<EditConnectionData>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<EditConnectionResult>>(DialogRef);
  private readonly api = inject(ConnectionsApi);
  private readonly nodes = inject(NodeApi);

  /** The connection as last read: its version goes in `If-Match`. */
  private readonly current = signal(this.data.connection);
  protected readonly previous = computed(() => scopeOfGrant(this.current()));
  protected readonly selection = signal<GrantScope>(scopeOfGrant(this.data.connection));
  protected readonly busy = signal(false);
  protected readonly stale = signal(false);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly foldersError = signal<string | null>(null);
  protected readonly actionsError = signal<string | null>(null);
  protected readonly canSave = computed(
    () => !this.busy() && sendableFolderIds(this.selection()).length > 0 && this.selection().actions.length > 0,
  );

  async ngOnInit(): Promise<void> {
    const checked = await checkGrantable(this.nodes, this.selection().folders);
    const problems = new Map(checked.map((folder) => [folder.id, folder.problem]));
    this.selection.update((scope) => ({
      ...scope,
      folders: scope.folders.map((folder) => {
        const problem = problems.get(folder.id);
        return problem ? { ...folder, problem } : folder;
      }),
    }));
  }

  protected choose(scope: GrantScope): void {
    this.selection.set(scope);
    this.foldersError.set(null);
    this.actionsError.set(null);
  }

  protected cancel(): void {
    this.ref.close();
  }

  protected async save(): Promise<void> {
    if (!this.canSave()) return;
    this.busy.set(true);
    this.error.set(null);
    this.choose(this.selection());
    const { grantId, version } = this.current();
    const scope = this.selection();
    try {
      await firstValueFrom(
        this.api.update(grantId, version, {
          scopeNodeIds: sendableFolderIds(scope),
          scopeActions: scope.actions,
          requireOutOfBandApproval: scope.requireApproval,
        }),
      );
      this.ref.close('saved');
      return;
    } catch (cause) {
      const error = toApiError(cause);
      const rejection = scopeRejection(error, scope);
      if (error.code === 'grant_not_found') this.ref.close('gone');
      else if (error.code === 'grant_version_mismatch') {
        this.data.conflicted();
        await this.reload(describeError(error));
      }
      else if (rejection) {
        this.selection.set(rejection.scope);
        this.foldersError.set(rejection.foldersError);
        this.actionsError.set(rejection.actionsError);
      } else this.error.set(describeError(error));
    }
    this.busy.set(false);
  }

  /** After a 412 the version is read again; what was chosen stays. */
  private async reload(warning: UserMessage): Promise<void> {
    try {
      const all = await firstValueFrom(this.api.list());
      const found = all.find((connection) => connection.grantId === this.current().grantId);
      if (!found) return this.ref.close('gone');
      this.current.set(found);
      this.stale.set(true);
      this.error.set(warning);
    } catch (cause) {
      this.error.set(describeError(toApiError(cause)));
    }
  }
}
