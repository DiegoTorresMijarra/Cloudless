import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { samePerson } from '../../../core/auth/same-person';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { Role } from '../../../shared/api/identity-api';
import { UserAdminApi, UserDetail } from '../../../shared/api/user-admin-api';
import { FormError } from '../../../shared/ui/form-error';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { AdminAssignmentsPanel } from '../assignments/admin-assignments-panel';
import { ReassignSpacesPanel } from '../spaces/reassign-spaces-panel';
import { ROLE_LABELS, STATUS_LABELS, allowedActions, assignableRoles } from './user-admin-rules';

const dateFormat = new Intl.DateTimeFormat('es-ES', { dateStyle: 'medium', timeStyle: 'short' });

/**
 * `/admin/users/:id`: data of one account and the actions the actor may perform (issue 0036). Actions the server would
 * refuse are not shown; if it refuses anyway (403/409) the message of the `code` is shown and nothing is reloaded.
 */
@Component({
  selector: 'app-user-detail-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, FormError, AdminAssignmentsPanel, ReassignSpacesPanel],
  template: `
    <p><a i18n routerLink="/admin/users">Volver a Usuarios</a></p>

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }
    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    @if (user(); as user) {
      <h1 class="mt-2">{{ user.displayName }}</h1>

      <section class="dc-card mt-6" aria-labelledby="user-data-title">
        <h2 i18n id="user-data-title">Datos</h2>
        <dl class="mt-4 grid grid-cols-[auto_1fr] gap-x-6 gap-y-2">
          <dt i18n class="font-medium">Nombre de usuario</dt>
          <dd data-testid="user-username">{{ user.userName }}</dd>
          <dt i18n class="font-medium">Rol</dt>
          <dd data-testid="user-role">{{ roleLabels[user.role] }}</dd>
          <dt i18n class="font-medium">Estado</dt>
          <dd data-testid="user-status">{{ statusLabels[user.status] }}</dd>
          <dt i18n class="font-medium">Bloqueado</dt>
          <dd data-testid="user-lock">{{ lockText() }}</dd>
          <dt i18n class="font-medium">Dispositivos activos</dt>
          <dd><span data-testid="user-devices">{{ user.activeDevices }}</span> · <a i18n [routerLink]="['/admin/users', user.id, 'devices']">Ver sus Dispositivos</a></dd>
          <dt i18n class="font-medium">Tokens activos</dt>
          <dd><span data-testid="user-tokens">{{ user.activeTokens }}</span> · <a i18n [routerLink]="['/admin/users', user.id, 'tokens']">Ver sus Tokens</a></dd>
          <dt i18n class="font-medium">Creado</dt>
          <dd>{{ format(user.createdAt) }}</dd>
          <dt i18n class="font-medium">Activado</dt>
          <dd>{{ user.activatedAt ? format(user.activatedAt) : notYet }}</dd>
        </dl>
      </section>

      @if (showAssignments()) {
        <section class="dc-card mt-6" aria-labelledby="user-assignments-title">
          <h2 i18n id="user-assignments-title">Asignaciones</h2>
          <app-admin-assignments-panel [adminId]="user.id" />
          <p class="mt-4">
            <a i18n [routerLink]="['/admin/audit']" [queryParams]="{ principalId: user.id, targetCreatedBy: user.id }">
              Acciones de este admin sobre usuarios que creó
            </a>
          </p>
        </section>
      }

      @if (showSpaces()) {
        <section class="dc-card mt-6" aria-labelledby="user-spaces-title">
          <h2 i18n id="user-spaces-title">Espacios</h2>
          <app-reassign-spaces-panel [userId]="user.id" />
        </section>
      }

      @if (actions(); as actions) {
        @if (actions.editProfile) {
          <section class="dc-card mt-6" aria-labelledby="user-profile-title">
            <h2 i18n id="user-profile-title">Nombre visible</h2>
            <form class="mt-4 flex max-w-md flex-col gap-4" [formGroup]="profile" (ngSubmit)="saveProfile()" novalidate>
              <div class="dc-field">
                <label i18n class="dc-label" for="user-display-name">Nombre visible</label>
                <input class="dc-input" id="user-display-name" type="text" formControlName="displayName" autocomplete="off" required />
              </div>
              <button i18n class="dc-button dc-button-secondary self-start" type="submit" [disabled]="busy()">Guardar el nombre</button>
            </form>
          </section>
        }

        @if (actions.changeRole) {
          <section class="dc-card mt-6" aria-labelledby="user-role-title">
            <h2 i18n id="user-role-title">Rol</h2>
            <div class="mt-4 flex flex-wrap items-end gap-4">
              <div class="dc-field">
                <label i18n class="dc-label" for="user-role">Rol</label>
                <select class="dc-input" id="user-role" [formControl]="role">
                  @for (option of roleOptions(); track option) {
                    <option [value]="option">{{ roleLabels[option] }}</option>
                  }
                </select>
              </div>
              <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" (click)="changeRole()">Cambiar el rol</button>
            </div>
          </section>
        }

        @if (hasAccountActions()) {
          <section class="dc-card mt-6" aria-labelledby="user-actions-title">
            <h2 i18n id="user-actions-title">Acciones</h2>
            <div class="mt-4 flex flex-wrap gap-3">
              @if (actions.reissueInvitation) {
                <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" (click)="reissueInvitation()">Regenerar invitación</button>
              }
              @if (actions.resetPassword) {
                <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" (click)="issuePasswordReset()">
                  Generar enlace de restablecimiento
                </button>
              }
              @if (actions.unlock) {
                <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" (click)="unlock()">Desbloquear</button>
              }
              @if (actions.deactivate) {
                <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" (click)="deactivate()">Desactivar</button>
              }
              @if (actions.reactivate) {
                <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" (click)="reactivate()">Reactivar</button>
              }
            </div>
          </section>
        }
      }
    }
  `,
})
export class UserDetailPage {
  protected readonly notYet = $localize`Todavía no`;
  private readonly api = inject(UserAdminApi);
  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);
  private readonly forms = inject(NonNullableFormBuilder);

  protected readonly roleLabels = ROLE_LABELS;
  protected readonly statusLabels = STATUS_LABELS;

  protected readonly user = signal<UserDetail | null>(null);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);

  protected readonly profile = this.forms.group({ displayName: ['', Validators.required] });
  protected readonly role = this.forms.control<Role>('user');

  protected readonly actions = computed(() => {
    const actor = this.auth.user();
    const target = this.user();
    return actor && target ? allowedActions(actor, target) : null;
  });
  protected readonly hasAccountActions = computed(() => {
    const a = this.actions();
    return !!a && (a.reissueInvitation || a.resetPassword || a.unlock || a.deactivate || a.reactivate);
  });
  /** Only the superadmin manages assignments, and only of an `admin` (the server answers not_an_admin otherwise). */
  protected readonly showAssignments = computed(() => this.auth.user()?.role === 'superadmin' && this.user()?.role === 'admin');
  /** Only the superadmin reassigns the Spaces of a deactivated account. */
  protected readonly showSpaces = computed(() => this.auth.user()?.role === 'superadmin' && this.user()?.status === 'deactivated');
  protected readonly roleOptions = computed(() => assignableRoles(this.auth.user()?.role ?? 'user'));
  protected readonly lockText = computed(() => {
    const user = this.user();
    if (!user?.locked) return $localize`No`;
    return user.lockoutEndsAt ? $localize`Bloqueado hasta ${this.format(user.lockoutEndsAt)}` : $localize`Bloqueado`;
  });

  private id = '';

  constructor() {
    const subscription = inject(ActivatedRoute).paramMap.subscribe((params) => {
      this.id = params.get('id') ?? '';
      this.user.set(null);
      this.status.set(null);
      this.error.set(null);
      void this.load();
    });
    inject(DestroyRef).onDestroy(() => subscription.unsubscribe());
  }

  protected format(value: string): string {
    return dateFormat.format(new Date(value));
  }

  protected saveProfile(): Promise<void> {
    const displayName = this.profile.getRawValue().displayName.trim();
    if (displayName === '') {
      this.error.set({ text: $localize`Escribe el nombre visible`, details: [] });
      return Promise.resolve();
    }
    return this.run(this.api.updateProfile(this.id, displayName), $localize`Nombre guardado`);
  }

  protected changeRole(): Promise<void> {
    return this.run(this.api.changeRole(this.id, this.role.value), $localize`Rol cambiado`);
  }

  protected unlock(): Promise<void> {
    return this.run(this.api.unlock(this.id), $localize`Usuario desbloqueado`);
  }

  protected async deactivate(): Promise<void> {
    const user = this.user();
    if (!user) return;
    const confirmed = await this.dialogs.confirm({
      title: $localize`¿Desactivar a ${user.displayName}?`,
      message: $localize`No podrá iniciar sesión y se revocarán sus Dispositivos, sus Tokens y sus sesiones. Podrás reactivar la cuenta más adelante.`,
      confirmLabel: $localize`Desactivar`,
    });
    if (confirmed) await this.run(this.api.deactivate(this.id), $localize`Usuario desactivado`);
  }

  protected async reactivate(): Promise<void> {
    const user = this.user();
    if (!user) return;
    const confirmed = await this.dialogs.confirm({
      title: $localize`¿Reactivar a ${user.displayName}?`,
      message: $localize`Podrá volver a iniciar sesión. Los Dispositivos y Tokens revocados no se recuperan.`,
      confirmLabel: $localize`Reactivar`,
    });
    if (confirmed) await this.run(this.api.reactivate(this.id), $localize`Usuario reactivado`);
  }

  protected async reissueInvitation(): Promise<void> {
    const stillThere = samePerson(this.auth);
    const result = await this.call(this.api.reissueInvitation(this.id));
    if (!result || !stillThere()) return;
    await this.dialogs.showOneTimeLink({
      title: $localize`Nueva invitación`,
      label: $localize`Enlace de invitación`,
      url: result.value.invitationUrl,
      expiresAt: result.value.expiresAt,
    });
  }

  protected async issuePasswordReset(): Promise<void> {
    const stillThere = samePerson(this.auth);
    const result = await this.call(this.api.issuePasswordReset(this.id));
    if (!result || !stillThere()) return;
    await this.dialogs.showOneTimeLink({
      title: $localize`Enlace de restablecimiento`,
      label: $localize`Enlace para restablecer la contraseña`,
      url: result.value.resetUrl,
      expiresAt: result.value.expiresAt,
    });
  }

  /** Runs an action and, if it succeeds, reloads the account and announces it. On error shows the message and keeps the data. */
  private async run(action: Observable<void>, done: string): Promise<void> {
    if ((await this.call(action)) === null) return;
    await this.load();
    if (this.error() === null) this.status.set(done);
  }

  /** `null` when it failed (the message is already shown) or another action was running. */
  private async call<T>(action: Observable<T>): Promise<{ value: T } | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    try {
      return { value: await firstValueFrom(action, { defaultValue: undefined as T }) };
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
      return null;
    } finally {
      this.busy.set(false);
    }
  }

  private async load(): Promise<void> {
    try {
      const user = await firstValueFrom(this.api.get(this.id));
      this.user.set(user);
      this.profile.setValue({ displayName: user.displayName });
      this.role.setValue(user.role);
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
