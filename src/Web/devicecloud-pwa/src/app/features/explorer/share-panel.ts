import { LiveAnnouncer } from '@angular/cdk/a11y';
import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, inject, signal } from '@angular/core';
import { firstValueFrom, Observable } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { describeError } from '../../core/http/error-messages';
import { toApiError } from '../../core/http/api-error';
import { AclApi, AclEntry, AclPrincipal, AclTemplate, NodeAcl } from '../../shared/api/acl-api';
import { DirectoryPrincipal } from '../../shared/api/directory-api';
import { NodeAction } from '../../shared/api/node-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Button } from '../../shared/ui/button';
import { actionList, ACTION_LABELS, ACTION_ORDER, TEMPLATE_LABELS } from './acl-text';
import { ExplainView } from './explain-view';
import { PrincipalPicker } from './principal-picker';

export interface SharePanelData {
  readonly nodeId: string;
  readonly name: string;
  readonly isFolder: boolean;
  readonly isRoot: boolean;
  /** Effective actions of the signed-in user on the Node. */
  readonly actions: ReadonlySet<NodeAction>;
}

interface Draft {
  readonly principal: AclPrincipal;
  readonly allow: ReadonlySet<NodeAction>;
  readonly deny: ReadonlySet<NodeAction>;
}

type Tab = 'permissions' | 'explain';

/**
 * «Compartir» (`authorization.md` 10.1): own and inherited ACEs, one ACE edited at a time, the inheritance switch and the
 * explanation of permissions. Every write carries the version of the last read; on 412 the ACL is read again and the draft stays.
 */
@Component({
  selector: 'app-share-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, ExplainView, PrincipalPicker],
  template: `
    <div class="dc-dialog max-h-[90vh] overflow-y-auto">
      <h2 id="share-title" class="break-words" tabindex="-1" i18n>Compartir {{ data.name }}</h2>
      <div class="mt-3 flex gap-2" role="tablist" aria-label="Apartados" i18n-aria-label (keydown)="switchTab($event)">
        @for (t of tabs; track t.id) {
          <button
            type="button"
            role="tab"
            class="dc-button"
            [class.dc-button-primary]="tab() === t.id"
            [class.dc-button-secondary]="tab() !== t.id"
            [id]="'share-tab-' + t.id"
            [attr.aria-selected]="tab() === t.id"
            [attr.tabindex]="tab() === t.id ? 0 : -1"
            (click)="tab.set(t.id)"
          >
            {{ t.label }}
          </button>
        }
      </div>

      <div class="mt-3" role="tabpanel" [attr.aria-labelledby]="'share-tab-' + tab()">
        @if (tab() === 'explain') {
          <app-explain-view [nodeId]="data.nodeId" [nodeName]="data.name" [acl]="acl()" />
        } @else {
          @if (error(); as message) {
            <p class="dc-alert" role="alert" data-alert="panel">{{ message }}</p>
          }
          @if (acl(); as current) {
            <h3 class="dc-list-heading" tabindex="-1">
              @if (data.isFolder) {
                <ng-container i18n>Permisos de esta carpeta</ng-container>
              } @else {
                <ng-container i18n>Permisos de este fichero</ng-container>
              }
            </h3>
            @if (current.entries.length === 0) {
              <p class="dc-hint" i18n>Aún no se ha compartido aquí con nadie.</p>
            }
            <ul class="mt-2 flex flex-col gap-2">
              @for (entry of current.entries; track entry.principal.type + entry.principal.id) {
                <li class="dc-card flex flex-wrap items-center gap-2" data-testid="ace">
                  <div class="min-w-0 flex-1 break-words">
                    <span class="font-semibold">{{ entry.principal.name ?? unknown }}</span>
                    @if (entry.principal.type === 'group') {
                      <span class="dc-badge ml-1" i18n>Grupo</span>
                    }
                    @if (entry.allow.length) {
                      <div i18n>Permite: {{ list(entry.allow) }}</div>
                    }
                    @if (entry.deny.length) {
                      <div i18n>Deniega: {{ list(entry.deny) }}</div>
                    }
                  </div>
                  @if (editable(entry)) {
                    <button dcButton variant="secondary" type="button" i18n [attr.aria-label]="editLabel(entry)" (click)="edit(entry.principal)">Editar</button>
                    <button dcButton variant="secondary" type="button" i18n [attr.aria-label]="removeLabel(entry)" [disabled]="!online()" [attr.aria-disabled]="busy()" (click)="remove(entry)">Quitar</button>
                  }
                </li>
              }
            </ul>

            <div data-testid="inherited">
              @for (origin of current.inherited; track $index) {
                <h3 class="mt-4 break-words">
                  @if (origin.name) {
                    <ng-container i18n>Heredado de {{ origin.name }}</ng-container>
                  } @else {
                    <ng-container i18n>Heredado de una carpeta que no puedes ver</ng-container>
                  }
                </h3>
                <ul class="mt-1">
                  @for (entry of origin.entries; track entry.principal.type + entry.principal.id) {
                    <li class="break-words" data-testid="inherited-ace">
                      <span class="font-semibold">{{ entry.principal.name ?? unknown }}</span>
                      @if (entry.allow.length) {
                        <ng-container i18n>· permite {{ list(entry.allow) }}</ng-container>
                      }
                      @if (entry.deny.length) {
                        <ng-container i18n>· deniega {{ list(entry.deny) }}</ng-container>
                      }
                    </li>
                  }
                </ul>
              }
            </div>

            @if (data.isFolder && !data.isRoot) {
              <label class="dc-touch mt-4 flex items-center gap-2">
                <input type="checkbox" data-testid="inheritance-cut" [checked]="current.inheritanceCut" [disabled]="!online()" [attr.aria-disabled]="busy()" (click)="toggleInheritance($event)" />
                <span i18n>Sin herencia: no aplicar los permisos de las carpetas superiores</span>
              </label>
            }

            <div class="mt-4">
              <app-principal-picker (picked)="add($event)" />
              <p class="dc-hint" role="status">{{ notice() }}</p>
            </div>

            @if (draft(); as d) {
              <form class="mt-3" data-testid="ace-form" (submit)="save($event)">
                <h3 class="dc-form-heading break-words" tabindex="-1" i18n>Permisos de {{ d.principal.name ?? unknown }}</h3>
                <div class="mt-2 flex flex-wrap gap-2" role="group" aria-label="Plantillas" i18n-aria-label>
                  @for (template of templates(); track template.name) {
                    <button type="button" class="dc-button dc-button-secondary" [disabled]="!grantable(template.actions)" [attr.aria-pressed]="matches(template)" (click)="apply(template)">
                      {{ templateLabels[template.name] }}
                    </button>
                  }
                </div>
                <table class="mt-2 w-full">
                  <thead>
                    <tr>
                      <th scope="col" class="text-left" i18n>Acción</th>
                      <th scope="col" i18n>Permitir</th>
                      <th scope="col" i18n>Denegar</th>
                    </tr>
                  </thead>
                  <tbody>
                    @for (action of actions; track action) {
                      <tr>
                        <th scope="row" class="text-left font-normal">{{ labels[action] }}</th>
                        <td class="text-center">
                          <label class="dc-touch inline-flex items-center justify-center">
                            <input type="checkbox" [attr.aria-label]="allowLabel(action)" [checked]="d.allow.has(action)" [disabled]="!data.actions.has(action)" (change)="flag('allow', action, $event)" />
                          </label>
                        </td>
                        <td class="text-center">
                          <label class="dc-touch inline-flex items-center justify-center">
                            <input type="checkbox" [attr.aria-label]="denyLabel(action)" [checked]="d.deny.has(action)" [disabled]="!data.actions.has(action)" (change)="flag('deny', action, $event)" />
                          </label>
                        </td>
                      </tr>
                    }
                  </tbody>
                </table>
                <p class="mt-2" [class.dc-warning]="moveWarning()" role="status" data-testid="move-warning">{{ moveWarning() }}</p>
                @if (saveError(); as message) {
                  <p class="dc-alert mt-2" role="alert" data-alert="save">{{ message }}</p>
                }
                <div class="mt-3 flex flex-wrap justify-end gap-3">
                  <button dcButton variant="secondary" type="button" (click)="cancel()" i18n>Cancelar</button>
                  <button dcButton type="submit" [disabled]="!online() || busy() || (d.allow.size === 0 && d.deny.size === 0)" i18n>Guardar</button>
                </div>
              </form>
            }
          }
        }
      </div>

      <div class="mt-4 flex justify-end">
        <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy()" (click)="close()" i18n>Cerrar</button>
      </div>
    </div>
  `,
})
export class SharePanel {
  protected readonly data = inject<SharePanelData>(DIALOG_DATA);
  protected readonly ref = inject(DialogRef);
  private readonly api = inject(AclApi);
  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);
  private readonly announcer = inject(LiveAnnouncer);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  protected readonly online = inject(ConnectivityService).online;

  protected readonly tabs: readonly { id: Tab; label: string }[] = [
    { id: 'permissions', label: $localize`Permisos` },
    { id: 'explain', label: $localize`¿Por qué?` },
  ];
  protected readonly actions = ACTION_ORDER;
  protected readonly labels = ACTION_LABELS;
  protected readonly templateLabels = TEMPLATE_LABELS;
  protected readonly list = actionList;
  protected readonly unknown = $localize`Nombre desconocido`;

  protected readonly tab = signal<Tab>('permissions');
  protected readonly acl = signal<NodeAcl | null>(null);
  protected readonly templates = signal<readonly AclTemplate[]>([]);
  protected readonly draft = signal<Draft | null>(null);
  protected readonly busy = signal(false);
  /** Failures to load, remove or switch the inheritance, shown at the top. */
  protected readonly error = signal<string | null>(null);
  /** Failure to save, shown next to the buttons of the form. */
  protected readonly saveError = signal<string | null>(null);
  protected readonly notice = signal('');

  /** Notice of `authorization.md` 10.1: it depends on the `allow` of the ACE being edited, template or not. */
  protected readonly moveWarning = computed(() => {
    const allow = this.draft()?.allow;
    if (!allow?.has('move')) return '';
    return allow.has('delete')
      ? $localize`Quien pueda mover y borrar también podrá llevárselo a otro Espacio en el que pueda escribir`
      : $localize`Podrá reorganizarlo dentro de este Espacio, pero no sacarlo a otro`;
  });

  constructor() {
    void this.load();
    firstValueFrom(this.api.templates()).then(
      (templates) => this.templates.set(templates),
      (error) => this.fail(error),
    );
  }

  /** The own ACE and ACEs with actions the signed-in user does not have are not offered (Q60, Q63). */
  protected editable(entry: AclEntry): boolean {
    return !this.isSelf(entry.principal) && this.grantable([...entry.allow, ...entry.deny]);
  }

  protected grantable(actions: readonly NodeAction[]): boolean {
    return actions.every((a) => this.data.actions.has(a));
  }

  protected editLabel(entry: AclEntry): string {
    return $localize`Editar los permisos de ${entry.principal.name ?? this.unknown}:name:`;
  }

  protected removeLabel(entry: AclEntry): string {
    return $localize`Quitar el acceso de ${entry.principal.name ?? this.unknown}:name:`;
  }

  protected allowLabel(action: NodeAction): string {
    return $localize`Permitir: ${ACTION_LABELS[action]}:action:`;
  }

  protected denyLabel(action: NodeAction): string {
    return $localize`Denegar: ${ACTION_LABELS[action]}:action:`;
  }

  protected matches(template: AclTemplate): boolean {
    const draft = this.draft();
    return !!draft && draft.deny.size === 0 && draft.allow.size === template.actions.length && template.actions.every((a) => draft.allow.has(a));
  }

  protected add(principal: DirectoryPrincipal): void {
    this.edit({ type: principal.type, id: principal.id, name: principal.displayName ?? principal.name });
  }

  protected edit(principal: AclPrincipal): void {
    const entry = this.acl()?.entries.find((e) => e.principal.type === principal.type && e.principal.id === principal.id);
    this.notice.set('');
    if (this.isSelf(principal) || (entry && !this.editable(entry))) {
      this.draft.set(null);
      this.notice.set(
        this.isSelf(principal)
          ? $localize`No puedes cambiar tus propios permisos`
          : $localize`Tiene permisos que tú no tienes: no puedes cambiar su acceso`,
      );
      return;
    }
    this.clearErrors();
    this.draft.set({ principal: entry?.principal ?? principal, allow: new Set(entry?.allow), deny: new Set(entry?.deny) });
    this.focus('.dc-form-heading');
  }

  protected apply(template: AclTemplate): void {
    this.draft.update((d) => d && { ...d, allow: new Set(template.actions), deny: new Set<NodeAction>() });
  }

  protected flag(side: 'allow' | 'deny', action: NodeAction, event: Event): void {
    const checked = (event.target as HTMLInputElement).checked;
    this.draft.update((d) => {
      if (!d) return d;
      const next = { allow: new Set(d.allow), deny: new Set(d.deny) };
      if (checked) {
        next[side].add(action);
        next[side === 'allow' ? 'deny' : 'allow'].delete(action);
      } else {
        next[side].delete(action);
      }
      return { principal: d.principal, ...next };
    });
  }

  protected cancel(): void {
    this.draft.set(null);
    this.clearErrors();
    this.focus('.dc-list-heading');
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const draft = this.draft();
    const acl = this.acl();
    if (!draft || !acl || this.busy() || (draft.allow.size === 0 && draft.deny.size === 0)) return;
    const ace = { allow: ACTION_ORDER.filter((a) => draft.allow.has(a)), deny: ACTION_ORDER.filter((a) => draft.deny.has(a)) };
    const saved = await this.write(
      this.api.putEntry(this.data.nodeId, draft.principal.type, draft.principal.id, ace, acl.version),
      $localize`Permisos guardados`,
      this.saveError,
    );
    if (saved) {
      this.draft.set(null);
      this.focus('.dc-list-heading');
    } else {
      // The button was disabled while saving, which drops the focus to the page.
      this.focus('[data-testid="ace-form"] button[type="submit"]');
    }
  }

  protected async remove(entry: AclEntry): Promise<void> {
    // `aria-disabled` instead of `disabled` while a write is in flight: the button keeps the focus if it fails.
    if (this.busy()) return;
    const name = entry.principal.name ?? this.unknown;
    const confirmed = await this.dialogs.confirm({
      title: $localize`Quitar el acceso`,
      message: $localize`Se quitarán los permisos que «${name}:name:» tiene en «${this.data.name}:node:».`,
      confirmLabel: $localize`Quitar`,
    });
    const acl = this.acl();
    if (!confirmed || !acl) return;
    const { type, id } = entry.principal;
    if (await this.write(this.api.deleteEntry(this.data.nodeId, type, id, acl.version), $localize`Acceso quitado`)) {
      if (this.draft()?.principal.id === id) this.draft.set(null);
      this.focus('.dc-list-heading');
    }
  }

  protected async toggleInheritance(event: Event): Promise<void> {
    // The box follows the server: it changes when the ACL is read again.
    event.preventDefault();
    if (this.busy()) return;
    const inherit = this.acl()?.inheritanceCut === true;
    if (
      !inherit &&
      !(await this.dialogs.confirm({
        title: $localize`Cortar la herencia`,
        message: $localize`Quien solo tenga acceso por las carpetas superiores dejará de verlo.`,
        confirmLabel: $localize`Cortar la herencia`,
      }))
    ) {
      return;
    }
    const acl = this.acl();
    if (acl) await this.write(this.api.setInheritance(this.data.nodeId, inherit, acl.version), $localize`Herencia cambiada`);
  }

  protected switchTab(event: KeyboardEvent): void {
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
    event.preventDefault();
    const next: Tab = this.tab() === 'permissions' ? 'explain' : 'permissions';
    this.tab.set(next);
    this.focus(`#share-tab-${next}`);
  }

  protected close(): void {
    if (!this.busy()) this.ref.close();
  }

  /** While a change is on its way the dialog stays: its outcome has to be seen. */
  private setBusy(busy: boolean): void {
    this.busy.set(busy);
    this.ref.disableClose = busy;
  }

  private async write(request: Observable<unknown>, done: string, failure = this.error): Promise<boolean> {
    this.setBusy(true);
    this.clearErrors();
    try {
      await firstValueFrom(request);
    } catch (error) {
      this.fail(error, failure);
      if (toApiError(error).status === 412) await this.load();
      this.setBusy(false);
      // The dialog may be scrolled away from the alert.
      this.reveal(failure === this.saveError ? '[data-alert="save"]' : '[data-alert="panel"]');
      return false;
    }
    await this.load();
    this.setBusy(false);
    void this.announcer.announce(done);
    return true;
  }

  private async load(): Promise<void> {
    try {
      this.acl.set(await firstValueFrom(this.api.acl(this.data.nodeId)));
    } catch (error) {
      this.fail(error);
    }
  }

  private fail(error: unknown, target = this.error): void {
    target.set(describeError(toApiError(error)).text);
  }

  private clearErrors(): void {
    this.error.set(null);
    this.saveError.set(null);
  }

  private reveal(selector: string): void {
    afterNextRender(() => this.host.nativeElement.querySelector(selector)?.scrollIntoView?.({ block: 'nearest' }), { injector: this.injector });
  }

  private isSelf(principal: AclPrincipal): boolean {
    return principal.type === 'user' && principal.id === this.auth.user()?.id;
  }

  private focus(selector: string): void {
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus(), { injector: this.injector });
  }
}
