import { ChangeDetectionStrategy, Component, OnDestroy, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { BROWSER_LOCATION } from '../../core/browser';
import { toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { NoticeService } from '../../core/notice/notice.service';
import { IdentityApi } from '../../shared/api/identity-api';
import { AuthLayout } from '../../shared/ui/auth-layout';
import { FormError } from '../../shared/ui/form-error';

/**
 * `request` is set by `/connect/authorize` when it needs the login cookie: only that endpoint of this origin is
 * accepted, so the parameter cannot become an open redirect.
 */
function pendingAuthorizeRequest(value: string | null): string | null {
  if (value === null) return null;
  return value === '/connect/authorize' || value.startsWith('/connect/authorize?') ? value : null;
}

/** `/login`: credentials against `POST /api/auth/login`, then Authorization Code + PKCE. */
@Component({
  selector: 'app-login-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, AuthLayout, FormError],
  template: `
    <app-auth-layout>
      <h1 i18n>Iniciar sesión</h1>
      @if (notice(); as notice) {
        <p role="status" class="dc-status mt-4">{{ notice }}</p>
      }
      <form class="mt-6 flex flex-col gap-4" [formGroup]="form" (ngSubmit)="submit()" novalidate [attr.aria-busy]="busy()">
        <div class="dc-field">
          <label i18n class="dc-label" for="login-username">Nombre de usuario</label>
          <input
            class="dc-input"
            id="login-username"
            formControlName="userName"
            autocomplete="username"
            autocapitalize="none"
            spellcheck="false"
            required
          />
        </div>
        <div class="dc-field">
          <label i18n class="dc-label" for="login-password">Contraseña</label>
          <input
            class="dc-input"
            id="login-password"
            type="password"
            formControlName="password"
            autocomplete="current-password"
            required
          />
        </div>
        <app-form-error [message]="error()" />
        <button i18n class="dc-button dc-button-primary" type="submit" [disabled]="busy()">Entrar</button>
      </form>
    </app-auth-layout>
  `,
})
export class LoginPage implements OnDestroy {
  private readonly api = inject(IdentityApi);
  private readonly auth = inject(AuthService);
  private readonly location = inject(BROWSER_LOCATION);
  private readonly notices = inject(NoticeService);
  private readonly request = pendingAuthorizeRequest(inject(ActivatedRoute).snapshot.queryParamMap.get('request'));

  protected readonly notice = this.notices.message;
  protected readonly form = inject(NonNullableFormBuilder).group({ userName: [''], password: [''] });
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);

  ngOnDestroy(): void {
    this.notices.dismiss();
  }

  protected async submit(): Promise<void> {
    if (this.busy()) return;
    const { userName, password } = this.form.getRawValue();
    if (!userName.trim() || !password) {
      this.error.set({ text: $localize`Escribe tu nombre de usuario y tu contraseña`, details: [] });
      return;
    }
    this.error.set(null);
    this.busy.set(true);
    try {
      await firstValueFrom(this.api.login(userName.trim(), password), { defaultValue: undefined });
    } catch (failure) {
      this.error.set(describeError(toApiError(failure)));
      this.form.controls.password.reset();
      this.busy.set(false);
      return;
    }
    this.notices.dismiss();
    if (this.request) this.location.assign(this.request);
    else this.auth.beginAuthorize();
  }
}
