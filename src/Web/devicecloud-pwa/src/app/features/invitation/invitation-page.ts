import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { BROWSER_LOCATION } from '../../core/browser';
import { toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { IdentityApi, InvitationInfo } from '../../shared/api/identity-api';
import { AuthLayout } from '../../shared/ui/auth-layout';
import { FormError } from '../../shared/ui/form-error';

const INVALID_LINK: UserMessage = { text: $localize`El enlace no es válido o ha caducado`, details: [] };
/** Token of the link: 32 random bytes in base64url (43 characters); anything else is not worth a request. */
const TOKEN_PATTERN = /^[A-Za-z0-9_-]{20,200}$/;

type State =
  | { readonly kind: 'loading' }
  | { readonly kind: 'unavailable'; readonly message: UserMessage }
  | { readonly kind: 'ready'; readonly info: InvitationInfo }
  | { readonly kind: 'done'; readonly info: InvitationInfo };

/**
 * `/invitation#<token>`: activation of a new account or password reset (docs/modules/identity.md section 9). The token
 * travels in the fragment, so it never reaches a server log; the page removes it from the address bar at once.
 */
@Component({
  selector: 'app-invitation-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, AuthLayout, FormError],
  template: `
    <app-auth-layout>
      @switch (state().kind) {
        @case ('loading') {
          <h1 i18n>Invitación</h1>
          <p i18n class="dc-hint mt-2" role="status">Comprobando el enlace…</p>
        }
        @case ('unavailable') {
          <h1 i18n>Invitación</h1>
          <div class="mt-4"><app-form-error [message]="unavailableMessage()" /></div>
          <p i18n class="mt-4">Pide a quien administra Device Cloud un enlace nuevo.</p>
        }
        @case ('ready') {
          <h1>{{ heading() }}</h1>
          <p i18n class="mt-2" data-testid="invitation-user">
            Cuenta <strong>{{ info()?.userName }}</strong> ({{ info()?.displayName }})
          </p>
          <form class="mt-6 flex flex-col gap-4" [formGroup]="form" (ngSubmit)="submit()" novalidate [attr.aria-busy]="busy()">
            <input type="text" class="sr-only" autocomplete="username" [value]="info()?.userName ?? ''" readonly tabindex="-1" aria-hidden="true" />
            <div class="dc-field">
              <label i18n class="dc-label" for="invitation-password">Contraseña nueva</label>
              <input
                class="dc-input"
                id="invitation-password"
                type="password"
                formControlName="password"
                autocomplete="new-password"
                aria-describedby="invitation-password-hint"
                required
              />
              <p i18n class="dc-hint" id="invitation-password-hint">Al menos 12 caracteres. Puedes usar una frase.</p>
            </div>
            <div class="dc-field">
              <label i18n class="dc-label" for="invitation-password-confirmation">Repite la contraseña</label>
              <input
                class="dc-input"
                id="invitation-password-confirmation"
                type="password"
                formControlName="passwordConfirmation"
                autocomplete="new-password"
                required
              />
            </div>
            <app-form-error [message]="error()" />
            <button i18n class="dc-button dc-button-primary" type="submit" [disabled]="busy()">Guardar la contraseña</button>
          </form>
        }
        @case ('done') {
          <h1>{{ heading() }}</h1>
          <p role="status" class="dc-status mt-4">{{ doneMessage() }}</p>
          <p class="mt-4"><a i18n routerLink="/login">Iniciar sesión</a></p>
        }
      }
    </app-auth-layout>
  `,
})
export class InvitationPage implements OnInit {
  private readonly api = inject(IdentityApi);
  private readonly location = inject(BROWSER_LOCATION);
  private token = '';

  protected readonly state = signal<State>({ kind: 'loading' });
  protected readonly form = inject(NonNullableFormBuilder).group({ password: [''], passwordConfirmation: [''] });
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);

  protected readonly info = computed(() => {
    const state = this.state();
    return state.kind === 'ready' || state.kind === 'done' ? state.info : null;
  });
  protected readonly unavailableMessage = computed(() => {
    const state = this.state();
    return state.kind === 'unavailable' ? state.message : null;
  });
  protected readonly heading = computed(() =>
    this.info()?.purpose === 'password_reset' ? $localize`Restablece tu contraseña` : $localize`Activa tu cuenta`,
  );
  protected readonly doneMessage = computed(() =>
    this.info()?.purpose === 'password_reset'
      ? $localize`Contraseña restablecida. Ya puedes iniciar sesión.`
      : $localize`Tu cuenta está activa. Ya puedes iniciar sesión.`,
  );

  async ngOnInit(): Promise<void> {
    this.token = this.location.hash();
    if (this.token) this.location.clearHash();
    if (!TOKEN_PATTERN.test(this.token)) {
      this.state.set({ kind: 'unavailable', message: INVALID_LINK });
      return;
    }
    try {
      const info = await firstValueFrom(this.api.inspectInvitation(this.token));
      this.state.set({ kind: 'ready', info });
    } catch (failure) {
      this.state.set({ kind: 'unavailable', message: this.unavailable(failure) });
    }
  }

  protected async submit(): Promise<void> {
    const state = this.state();
    if (this.busy() || state.kind !== 'ready') return;
    const { password, passwordConfirmation } = this.form.getRawValue();
    if (!password) {
      this.error.set({ text: $localize`Escribe una contraseña`, details: [] });
      return;
    }
    if (password !== passwordConfirmation) {
      this.error.set({ text: $localize`Las contraseñas no coinciden`, details: [] });
      return;
    }
    this.error.set(null);
    this.busy.set(true);
    try {
      await firstValueFrom(this.api.acceptInvitation(this.token, password), { defaultValue: undefined });
      this.token = '';
      this.state.set({ kind: 'done', info: state.info });
    } catch (failure) {
      const apiError = toApiError(failure);
      if (apiError.code === 'invitation_invalid') this.state.set({ kind: 'unavailable', message: INVALID_LINK });
      else this.error.set(describeError(apiError));
    } finally {
      this.busy.set(false);
    }
  }

  private unavailable(failure: unknown): UserMessage {
    const apiError = toApiError(failure);
    return apiError.code === 'invitation_invalid' || apiError.status === 404 ? INVALID_LINK : describeError(apiError);
  }
}
