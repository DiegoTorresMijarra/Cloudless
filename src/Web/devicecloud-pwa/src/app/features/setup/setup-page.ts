import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { SetupStatusService } from '../../core/auth/setup-status.service';
import { toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { NoticeService } from '../../core/notice/notice.service';
import { IdentityApi } from '../../shared/api/identity-api';
import { AuthLayout } from '../../shared/ui/auth-layout';
import { FormError } from '../../shared/ui/form-error';

export const SETUP_DONE_NOTICE = $localize`La instalación está lista. Inicia sesión con tu cuenta.`;

/** First start wizard (`/setup`): creates the superadmin with the installation code of the server log. */
@Component({
  selector: 'app-setup-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, AuthLayout, FormError],
  template: `
    <app-auth-layout>
      <h1 i18n>Configura Device Cloud</h1>
      <p i18n class="dc-hint mt-2">
        Crea la cuenta de superadministrador. El código de instalación aparece en el registro del servidor al arrancar
        por primera vez.
      </p>
      <form class="mt-6 flex flex-col gap-4" [formGroup]="form" (ngSubmit)="submit()" novalidate [attr.aria-busy]="busy()">
        <div class="dc-field">
          <label i18n class="dc-label" for="setup-code">Código de instalación</label>
          <input
            class="dc-input font-mono uppercase"
            id="setup-code"
            formControlName="installationCode"
            autocomplete="off"
            autocapitalize="characters"
            spellcheck="false"
            required
          />
        </div>
        <div class="dc-field">
          <label i18n class="dc-label" for="setup-username">Nombre de usuario</label>
          <input
            class="dc-input"
            id="setup-username"
            formControlName="userName"
            autocomplete="username"
            autocapitalize="none"
            spellcheck="false"
            aria-describedby="setup-username-hint"
            required
          />
          <p i18n class="dc-hint" id="setup-username-hint">Entre 3 y 64 caracteres: letras sin tildes, números, punto, guion o guion bajo.</p>
        </div>
        <div class="dc-field">
          <label i18n class="dc-label" for="setup-display-name">Nombre visible</label>
          <input class="dc-input" id="setup-display-name" formControlName="displayName" autocomplete="name" required />
        </div>
        <div class="dc-field">
          <label i18n class="dc-label" for="setup-password">Contraseña</label>
          <input
            class="dc-input"
            id="setup-password"
            type="password"
            formControlName="password"
            autocomplete="new-password"
            aria-describedby="setup-password-hint"
            required
          />
          <p i18n class="dc-hint" id="setup-password-hint">Al menos 12 caracteres. Puedes usar una frase.</p>
        </div>
        <div class="dc-field">
          <label i18n class="dc-label" for="setup-password-confirmation">Repite la contraseña</label>
          <input
            class="dc-input"
            id="setup-password-confirmation"
            type="password"
            formControlName="passwordConfirmation"
            autocomplete="new-password"
            required
          />
        </div>
        <app-form-error [message]="error()" />
        <button i18n class="dc-button dc-button-primary" type="submit" [disabled]="busy()">Crear la cuenta</button>
      </form>
    </app-auth-layout>
  `,
})
export class SetupPage {
  private readonly api = inject(IdentityApi);
  private readonly setup = inject(SetupStatusService);
  private readonly notices = inject(NoticeService);
  private readonly router = inject(Router);

  protected readonly form = inject(NonNullableFormBuilder).group({
    installationCode: [''],
    userName: [''],
    displayName: [''],
    password: [''],
    passwordConfirmation: [''],
  });
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);

  protected async submit(): Promise<void> {
    if (this.busy()) return;
    const { installationCode, userName, displayName, password, passwordConfirmation } = this.form.getRawValue();
    if (!installationCode.trim() || !userName.trim() || !displayName.trim() || !password) {
      this.error.set({ text: $localize`Rellena todos los campos`, details: [] });
      return;
    }
    if (password !== passwordConfirmation) {
      this.error.set({ text: $localize`Las contraseñas no coinciden`, details: [] });
      return;
    }
    this.error.set(null);
    this.busy.set(true);
    try {
      await firstValueFrom(
        this.api.completeSetup({ installationCode: installationCode.trim(), userName: userName.trim(), displayName: displayName.trim(), password }),
      );
      this.finish(SETUP_DONE_NOTICE);
    } catch (failure) {
      const apiError = toApiError(failure);
      if (apiError.code === 'setup_already_completed') {
        this.finish($localize`La instalación ya estaba configurada. Inicia sesión.`);
        return;
      }
      this.error.set(describeError(apiError));
      this.busy.set(false);
    }
  }

  private finish(notice: string): void {
    this.setup.markCompleted();
    this.notices.show(notice);
    void this.router.navigateByUrl('/login', { replaceUrl: true });
  }
}
