import { ChangeDetectionStrategy, Component, computed, inject, input, model } from '@angular/core';
import { TokenAction, TOKEN_ACTIONS } from '../api/token-api';
import { AppDialogs } from '../ui/app-dialogs';
import { Button } from '../ui/button';
import { FolderDestination, FolderPicker, FolderPickerData } from '../ui/folder-picker';
import { untrustedText } from '../ui/untrusted-text';
import { GRANT_ACTION_GROUPS, GrantActionGroup, GrantScope } from './grant-scope';

const PATH_GRAPHEMES = 200;

/**
 * Editor of the scope of a grant: folders, actions and approval of destructive actions. `previous` is the grant in
 * force, to show what gets wider. Also meant to edit a connection (issue 0294).
 */
@Component({
  selector: 'dc-scope-editor',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <fieldset class="min-w-0">
      <legend class="font-medium" i18n>Carpetas a las que tendrá acceso</legend>
      @if (value().folders.length) {
        <ul class="mt-2 space-y-2">
          @for (folder of folders(); track folder.id) {
            <li data-testid="scope-folder" class="flex flex-wrap items-center gap-3">
              <span class="min-w-0 break-all">{{ folder.name }}</span>
              @if (folder.added) {
                <strong i18n>Nueva</strong>
              }
              @if (folder.problem === 'gone') {
                <span class="dc-field-error" i18n>Ya no existe: no se incluirá</span>
              } @else if (folder.problem === 'denied') {
                <span class="dc-field-error" i18n>No se incluirá: no tienes permiso para concederla</span>
              } @else if (folder.problem === 'trashed') {
                <span class="dc-field-error" i18n>Está en la papelera: no se incluirá</span>
              }
              <button dcButton variant="secondary" type="button" (click)="remove(folder.id)">
                <span i18n>Quitar</span> <span class="sr-only">{{ folder.name }}</span>
              </button>
            </li>
          }
        </ul>
      }
      @if (canPick()) {
        <button dcButton variant="secondary" type="button" class="mt-2" data-testid="scope-add-folder" (click)="add()" i18n>
          Añadir carpeta
        </button>
      }
      @if (foldersError(); as error) {
        <p class="dc-field-error mt-2" role="alert" data-testid="scope-folders-error">{{ error }}</p>
      }
    </fieldset>

    <fieldset class="mt-4 min-w-0">
      <legend class="font-medium" i18n>Qué podrá hacer en ellas</legend>
      @for (group of groups; track group.label) {
        <label class="flex min-h-11 items-center gap-3">
          <input
            type="checkbox"
            class="h-5 w-5"
            [attr.data-action]="group.actions[0]"
            [checked]="has(group)"
            (change)="toggle(group, $event)"
          />
          <span>{{ group.label }}</span>
          @if (isNew(group)) {
            <strong data-testid="scope-action-new" i18n>Nueva</strong>
          }
        </label>
      }
      @if (actionsError(); as error) {
        <p class="dc-field-error" role="alert" data-testid="scope-actions-error">{{ error }}</p>
      }
    </fieldset>

    <label class="mt-4 flex min-h-11 items-start gap-3">
      <input
        type="checkbox"
        class="mt-1 h-5 w-5 shrink-0"
        data-testid="scope-require-approval"
        [checked]="value().requireApproval"
        (change)="requireApproval($event)"
      />
      <span i18n>Exigir que apruebe en Device Cloud las acciones destructivas (recomendado si el cliente funciona sin supervisión)</span>
    </label>

    @if (widened()) {
      <p class="mt-3 font-medium" role="status" data-testid="scope-widened" i18n>
        Amplías el acceso respecto a lo concedido antes.
      </p>
    }
  `,
})
export class ScopeEditor {
  readonly value = model.required<GrantScope>();
  readonly previous = input<GrantScope | null>(null);
  /** The folder picker needs the Session of the person who grants. */
  readonly canPick = input(false);
  readonly foldersError = input<string | null>(null);
  readonly actionsError = input<string | null>(null);

  private readonly dialogs = inject(AppDialogs);
  protected readonly groups = GRANT_ACTION_GROUPS;

  protected readonly folders = computed(() => {
    const previous = this.previous();
    const known = new Set(previous?.folders.map((folder) => folder.id));
    return this.value().folders.map((folder) => ({
      ...folder,
      name: folder.path === null ? folder.id : untrustedText(folder.path, PATH_GRAPHEMES),
      added: !!previous && !known.has(folder.id),
    }));
  });

  protected readonly widened = computed(() => {
    const previous = this.previous();
    if (!previous) return false;
    return (
      this.folders().some((folder) => folder.added) ||
      this.value().actions.some((action) => !previous.actions.includes(action)) ||
      (previous.requireApproval && !this.value().requireApproval)
    );
  });

  protected has(group: GrantActionGroup): boolean {
    return group.actions.every((action) => this.value().actions.includes(action));
  }

  protected isNew(group: GrantActionGroup): boolean {
    const previous = this.previous();
    return !!previous && this.has(group) && group.actions.some((action) => !previous.actions.includes(action));
  }

  protected toggle(group: GrantActionGroup, event: Event): void {
    const on = (event.target as HTMLInputElement).checked;
    this.value.update((scope) => ({
      ...scope,
      actions: TOKEN_ACTIONS.filter((action: TokenAction) =>
        group.actions.includes(action) ? on : scope.actions.includes(action),
      ),
    }));
  }

  protected requireApproval(event: Event): void {
    const requireApproval = (event.target as HTMLInputElement).checked;
    this.value.update((scope) => ({ ...scope, requireApproval }));
  }

  protected remove(id: string): void {
    this.value.update((scope) => ({ ...scope, folders: scope.folders.filter((folder) => folder.id !== id) }));
  }

  protected async add(): Promise<void> {
    const data: FolderPickerData = {
      title: $localize`Elegir carpeta`,
      confirmLabel: $localize`Añadir esta carpeta`,
      action: 'token.issue',
      withPath: true,
    };
    const chosen = await this.dialogs.open<FolderDestination, FolderPickerData>(FolderPicker, {
      data,
      labelledBy: 'folder-picker-title',
    });
    if (!chosen) return;
    const folder = { id: chosen.nodeId, path: chosen.path ?? chosen.name };
    this.value.update((scope) => ({
      ...scope,
      folders: scope.folders.some((known) => known.id === folder.id)
        ? scope.folders.map((known) => (known.id === folder.id ? folder : known))
        : [...scope.folders, folder],
    }));
  }
}
