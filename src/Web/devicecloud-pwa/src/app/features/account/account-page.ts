import { ChangeDetectionStrategy, Component, ElementRef, Injector, OnInit, afterNextRender, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { SecurityNoticeState } from '../../core/security/security-notice-state';
import {
  IdentityApi,
  OwnSession,
  PasswordResetRecord,
  Role,
  SecurityActivity,
  SessionKind,
} from '../../shared/api/identity-api';
import { SHELL } from '../../shared/native/shell';
import { FormError } from '../../shared/ui/form-error';
import { formatDateTime } from '../../shared/ui/format';

const ROLE_LABELS: Readonly<Record<Role, string>> = {
  user: $localize`Usuario`,
  admin: $localize`Administrador`,
  superadmin: $localize`Superadministrador`,
};

const SESSION_KIND_LABELS: Readonly<Record<SessionKind, string>> = {
  pwa: $localize`Navegador`,
  device: $localize`Dispositivo`,
  oauth_client: $localize`Aplicación conectada`,
};

const dateFormat = new Intl.DateTimeFormat('es-ES', { dateStyle: 'medium', timeStyle: 'short' });

/** `/account`: profile, password change, own Sessions and security activity (docs/modules/identity.md sections 9 and 12.1). */
@Component({
  selector: 'app-account-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, FormError],
  template: `
    <h1 i18n>Tu cuenta</h1>
    <p class="mt-2"><a i18n class="dc-touch" routerLink="/tokens">Tokens</a></p>
    <p class="mt-2"><a i18n class="dc-touch" routerLink="/account/connections">Conexiones de IA</a></p>
    @if (native) {
      <p class="mt-2"><a i18n class="dc-touch" routerLink="/setup/server">Cambiar de servidor</a></p>
    }

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }

    <section class="dc-card mt-6" aria-labelledby="account-profile-title">
      <h2 i18n id="account-profile-title">Perfil</h2>
      @if (user(); as user) {
        <dl class="mt-4 grid grid-cols-[auto_1fr] gap-x-6 gap-y-2">
          <dt i18n class="font-medium">Nombre visible</dt>
          <dd data-testid="profile-display-name">{{ user.displayName }}</dd>
          <dt i18n class="font-medium">Nombre de usuario</dt>
          <dd data-testid="profile-username">{{ user.userName }}</dd>
          <dt i18n class="font-medium">Rol</dt>
          <dd data-testid="profile-role">{{ roleLabel() }}</dd>
        </dl>
      }
    </section>

    <section class="dc-card mt-6" aria-labelledby="account-password-title">
      <h2 i18n id="account-password-title">Cambiar la contraseña</h2>
      <p i18n class="dc-hint mt-1">Al cambiarla se cierran tus demás sesiones del navegador y de las aplicaciones conectadas.</p>
      <form class="mt-4 flex max-w-md flex-col gap-4" [formGroup]="passwordForm" (ngSubmit)="changePassword()" novalidate [attr.aria-busy]="changingPassword()">
        <input type="text" class="sr-only" autocomplete="username" [value]="user()?.userName ?? ''" readonly tabindex="-1" aria-hidden="true" />
        <div class="dc-field">
          <label i18n class="dc-label" for="account-current-password">Contraseña actual</label>
          <input #currentPassword class="dc-input" id="account-current-password" type="password" formControlName="currentPassword" autocomplete="current-password" required />
        </div>
        <div class="dc-field">
          <label i18n class="dc-label" for="account-new-password">Contraseña nueva</label>
          <input
            class="dc-input"
            id="account-new-password"
            type="password"
            formControlName="newPassword"
            autocomplete="new-password"
            aria-describedby="account-new-password-hint"
            required
          />
          <p i18n class="dc-hint" id="account-new-password-hint">Al menos 12 caracteres. Puedes usar una frase.</p>
        </div>
        <div class="dc-field">
          <label i18n class="dc-label" for="account-new-password-confirmation">Repite la contraseña nueva</label>
          <input
            class="dc-input"
            id="account-new-password-confirmation"
            type="password"
            formControlName="newPasswordConfirmation"
            autocomplete="new-password"
            required
          />
        </div>
        <app-form-error [message]="passwordError()" />
        <button i18n class="dc-button dc-button-primary self-start" type="submit" [disabled]="changingPassword()">Cambiar la contraseña</button>
      </form>
    </section>

    <section class="dc-card mt-6" aria-labelledby="account-sessions-title">
      <h2 i18n id="account-sessions-title">Sesiones abiertas</h2>
      <app-form-error [message]="sessionsError()" />
      @if (sessions(); as sessions) {
        <ul class="mt-4 flex flex-col divide-y divide-gray-200 dark:divide-gray-800">
          @for (session of sessions; track session.id) {
            <li class="flex flex-wrap items-center justify-between gap-3 py-3" data-testid="session">
              <div [id]="'session-' + session.id">
                <p class="font-medium">
                  {{ kindLabel(session) }}
                  @if (session.current) {
                    <span i18n class="ms-2 rounded bg-blue-100 px-2 py-0.5 text-sm text-blue-900 dark:bg-blue-900 dark:text-blue-100">Esta sesión</span>
                  }
                </p>
                <p class="dc-hint">
                  <ng-container i18n>Iniciada el {{ formatDate(session.createdAt) }}</ng-container>
                  @if (session.lastUsedAt) {
                    <ng-container i18n>· último uso el {{ formatDate(session.lastUsedAt) }}</ng-container>
                  }
                </p>
              </div>
              @if (session.kind !== 'device') {
                <button i18n
                  class="dc-button dc-button-secondary"
                  type="button"
                  [attr.aria-describedby]="'session-' + session.id"
                  [disabled]="revoking() === session.id"
                  (click)="revoke(session)"
                >
                  Cerrar esta sesión
                </button>
              }
            </li>
          } @empty {
            <li i18n class="py-3">No hay sesiones abiertas.</li>
          }
        </ul>
        <p i18n class="dc-hint mt-2">Las sesiones de tus dispositivos se gestionan desde la página de cada Dispositivo.</p>
      } @else if (!sessionsError()) {
        <p i18n class="dc-hint mt-4">Cargando…</p>
      }
    </section>

    <section class="dc-card mt-6" aria-labelledby="account-security-title" data-testid="security-activity">
      <h2 i18n id="account-security-title">Actividad de seguridad</h2>
      <app-form-error [message]="activityError()" />
      @if (activity(); as activity) {
        <p class="mt-4">{{ passwordChange(activity) }}</p>
        <h3 i18n class="mt-4 font-medium">Restablecimientos de la contraseña</h3>
        <ul class="mt-2 flex flex-col divide-y divide-gray-200 dark:divide-gray-800">
          @for (reset of activity.resets; track reset.issuedAt) {
            <li class="py-3" data-testid="security-reset">
              <p>{{ resetBy(reset) }}</p>
              <p class="dc-hint">{{ readState(reset) }}</p>
            </li>
          } @empty {
            <li i18n class="py-3">Nadie te ha restablecido la contraseña en los últimos 365 días.</li>
          }
        </ul>
      } @else if (!activityError()) {
        <p i18n class="dc-hint mt-4">Cargando…</p>
      }
    </section>
  `,
})
export class AccountPage implements OnInit {
  private readonly api = inject(IdentityApi);
  private readonly auth = inject(AuthService);

  protected readonly native = inject(SHELL).native;
  protected readonly user = this.auth.user;
  protected readonly roleLabel = computed(() => {
    const role = this.user()?.role;
    return role ? ROLE_LABELS[role] ?? role : '';
  });
  protected readonly status = signal<string | null>(null);
  protected readonly sessions = signal<OwnSession[] | null>(null);
  protected readonly sessionsError = signal<UserMessage | null>(null);
  protected readonly revoking = signal<string | null>(null);

  protected readonly passwordForm = inject(NonNullableFormBuilder).group({
    currentPassword: [''],
    newPassword: [''],
    newPasswordConfirmation: [''],
  });
  protected readonly changingPassword = signal(false);
  protected readonly passwordError = signal<UserMessage | null>(null);

  protected readonly activity = signal<SecurityActivity | null>(null);
  protected readonly activityError = signal<UserMessage | null>(null);
  private readonly currentPassword = viewChild.required<ElementRef<HTMLInputElement>>('currentPassword');
  /** The last load wins: marking two notices reloads twice. */
  private activityLoad = 0;

  constructor() {
    const notices = inject(SecurityNoticeState);
    const injector = inject(Injector);
    effect(() => {
      notices.acknowledged();
      untracked(() => void this.loadActivity());
    });
    effect(() => {
      if (!notices.passwordRequested()) return;
      untracked(() => notices.passwordRequested.set(false));
      afterNextRender(() => this.currentPassword().nativeElement.focus(), { injector });
    });
  }

  ngOnInit(): void {
    void this.loadSessions();
  }

  protected kindLabel(session: OwnSession): string {
    // The Android app also signs in with a `pwa` Session: only its client tells it apart from a browser.
    if (session.kind === 'pwa' && session.clientId === 'devicecloud-android') return $localize`App Android`;
    const label = SESSION_KIND_LABELS[session.kind] ?? session.kind;
    return session.kind === 'oauth_client' ? `${label} (${session.clientId})` : label;
  }

  protected formatDate(value: string): string {
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? value : dateFormat.format(date);
  }

  protected passwordChange(activity: SecurityActivity): string {
    return activity.passwordChangedAt
      ? $localize`Último cambio de tu contraseña: ${formatDateTime(activity.passwordChangedAt)}:date:`
      : $localize`No has cambiado la contraseña desde que activaste la cuenta.`;
  }

  protected resetBy({ issuedBy, issuedAt }: PasswordResetRecord): string {
    const date = formatDateTime(issuedAt);
    return issuedBy
      ? $localize`La restableció ${issuedBy.displayName}:name: (${issuedBy.userName}:userName:) el ${date}:date:`
      : $localize`Se restableció desde el servidor el ${date}:date:`;
  }

  protected readState({ acknowledgedAt }: PasswordResetRecord): string {
    return acknowledgedAt
      ? $localize`Marcado como leído el ${formatDateTime(acknowledgedAt)}:date:`
      : $localize`Sin marcar como leído`;
  }

  protected async revoke(session: OwnSession): Promise<void> {
    this.revoking.set(session.id);
    this.status.set(null);
    this.sessionsError.set(null);
    try {
      await firstValueFrom(this.api.revokeSession(session.id), { defaultValue: undefined });
      if (session.current) {
        await this.auth.logout();
        return;
      }
      this.sessions.update((list) => list?.filter((s) => s.id !== session.id) ?? null);
      this.status.set($localize`Sesión cerrada`);
    } catch (failure) {
      const apiError = toApiError(failure);
      if (apiError.code === 'session_not_found') this.sessions.update((list) => list?.filter((s) => s.id !== session.id) ?? null);
      this.sessionsError.set(describeError(apiError));
    } finally {
      this.revoking.set(null);
    }
  }

  protected async changePassword(): Promise<void> {
    if (this.changingPassword()) return;
    const { currentPassword, newPassword, newPasswordConfirmation } = this.passwordForm.getRawValue();
    if (!currentPassword || !newPassword) {
      this.passwordError.set({ text: $localize`Escribe la contraseña actual y la nueva`, details: [] });
      return;
    }
    if (newPassword !== newPasswordConfirmation) {
      this.passwordError.set({ text: $localize`Las contraseñas no coinciden`, details: [] });
      return;
    }
    this.passwordError.set(null);
    this.status.set(null);
    this.changingPassword.set(true);
    try {
      await firstValueFrom(this.api.changePassword(currentPassword, newPassword), { defaultValue: undefined });
      this.passwordForm.reset();
      this.status.set($localize`Contraseña cambiada. Se han cerrado tus demás sesiones.`);
      void this.loadSessions();
      void this.loadActivity();
    } catch (failure) {
      this.passwordError.set(describeError(toApiError(failure)));
      if (toApiError(failure).code === 'session_revocation_failed') {
        this.passwordForm.reset();
        void this.loadSessions();
      }
    } finally {
      this.changingPassword.set(false);
    }
  }

  private async loadActivity(): Promise<void> {
    const load = ++this.activityLoad;
    try {
      const activity = await firstValueFrom(this.api.securityActivity());
      if (load !== this.activityLoad) return;
      this.activity.set(activity);
      this.activityError.set(null);
    } catch (failure) {
      if (load === this.activityLoad) this.activityError.set(describeError(toApiError(failure)));
    }
  }

  private async loadSessions(): Promise<void> {
    try {
      this.sessions.set(await firstValueFrom(this.api.sessions()));
    } catch (failure) {
      this.sessionsError.set(describeError(toApiError(failure)));
    }
  }
}
