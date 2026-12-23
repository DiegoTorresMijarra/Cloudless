import { ChangeDetectionStrategy, Component, ElementRef, Injector, OnInit, afterNextRender, inject, input, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { SpaceApi, SpaceDetail } from '../../../shared/api/space-api';
import { UserAdminApi, UserSummary } from '../../../shared/api/user-admin-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { FormError } from '../../../shared/ui/form-error';
import { userLabel } from './space-owners';

/** The Spaces of a deactivated account and their reassignment to an active user (superadmin only, issue 0163). */
@Component({
  selector: 'app-reassign-spaces-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormError],
  template: `
    @if (status(); as status) {
      <p role="status" tabindex="-1" class="dc-status mt-4">{{ status }}</p>
    }
    @if (spaces(); as spaces) {
      @if (spaces.length === 0) {
        <p i18n class="mt-4">No es propietario de ningún Espacio.</p>
      } @else {
        <ul class="mt-4 list-disc ps-5">
          @for (space of spaces; track space.id) {
            <li data-testid="reassign-space" class="break-all">{{ space.name }}</li>
          }
        </ul>
        <form class="mt-4 flex flex-wrap items-end gap-4" (submit)="reassign($event)" novalidate>
          <div class="dc-field min-w-0 max-w-full">
            <label i18n class="dc-label" for="reassign-target">Nuevo propietario</label>
            <select class="dc-input" id="reassign-target" (change)="choose($event)">
              <option i18n value="">Elige una persona</option>
              @for (user of targets(); track user.id) {
                <option [value]="user.id" [selected]="user.id === target()">{{ label(user) }}</option>
              }
            </select>
          </div>
          <button i18n class="dc-button dc-button-secondary" type="submit" [attr.aria-disabled]="busy()">Reasignar Espacios</button>
        </form>
      }
    }
    <div class="mt-4 empty:hidden"><app-form-error [message]="error()" /></div>
  `,
})
export class ReassignSpacesPanel implements OnInit {
  readonly userId = input.required<string>();

  private readonly api = inject(SpaceApi);
  private readonly userApi = inject(UserAdminApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  protected readonly label = userLabel;
  protected readonly spaces = signal<readonly SpaceDetail[] | null>(null);
  protected readonly targets = signal<readonly UserSummary[]>([]);
  protected readonly target = signal('');
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);

  ngOnInit(): void {
    void this.load();
    void this.loadTargets();
  }

  protected choose(event: Event): void {
    this.target.set((event.target as HTMLSelectElement).value);
  }

  protected async reassign(event: Event): Promise<void> {
    event.preventDefault();
    if (this.busy()) return;
    this.status.set(null);
    this.error.set(null);
    const target = this.targets().find((user) => user.id === this.target());
    if (!target) {
      this.error.set({ text: $localize`Elige la persona que recibirá los Espacios`, details: [] });
      return;
    }
    this.busy.set(true);
    try {
      const confirmed = await this.dialogs.confirm({
        title: $localize`¿Reasignar los Espacios a ${target.displayName}?`,
        message: $localize`Pasará a ser su propietario. Un Espacio personal se convierte en compartido.`,
        confirmLabel: $localize`Reasignar`,
      });
      if (!confirmed) return;
      const { reassignedSpaceIds } = await firstValueFrom(this.api.reassignFrom(this.userId(), target.id));
      await this.load();
      this.status.set($localize`Espacios reasignados a ${target.displayName}\: ${reassignedSpaceIds.length}`);
      // The form and its button are gone: the focus goes to what happened.
      afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>('[role="status"]')?.focus(), { injector: this.injector });
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    } finally {
      this.busy.set(false);
    }
  }

  private async loadTargets(): Promise<void> {
    try {
      const users = await firstValueFrom(this.userApi.list({ status: 'active' }));
      this.targets.set(users.filter((user) => user.id !== this.userId()));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }

  private async load(): Promise<void> {
    try {
      this.spaces.set(await firstValueFrom(this.api.listManaged(this.userId())));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
