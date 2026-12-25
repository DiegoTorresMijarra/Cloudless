import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { DeviceCloudSecurityStorage, originOf } from '../../core/auth/security-storage';
import { BROWSER_LOCATION } from '../../core/browser';
import { UserMessage } from '../../core/http/error-messages';
import { bridgeErrorCode } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP, SHELL } from '../../shared/native/shell';
import { AuthLayout } from '../../shared/ui/auth-layout';
import { FormError } from '../../shared/ui/form-error';
import { injectFocus } from '../../shared/ui/focus';
import { describeBridgeError } from '../../core/http/error-messages';

/** «Conectar con tu servidor» (`/setup/server`, only in the Android app; pwa.md section 15.2). */
@Component({
  selector: 'app-server-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, AuthLayout, FormError],
  template: `
    <app-auth-layout>
      <h1 i18n tabindex="-1">Conectar con tu servidor</h1>
      <div role="status">
        @if (unlinked) {
          <p i18n class="mt-2">Este móvil ya no está vinculado. El servidor no se entera: si sigue en «Dispositivos», revócalo allí.</p>
        }
      </div>
      <p i18n class="dc-hint mt-2">Escribe la dirección de tu servidor de Device Cloud. Tiene que empezar por https://.</p>
      <form class="mt-6 flex flex-col gap-4" [formGroup]="form" (ngSubmit)="submit()" novalidate [attr.aria-busy]="busy()">
        <div class="dc-field">
          <label i18n class="dc-label" for="server-url">Dirección principal</label>
          <input
            class="dc-input"
            id="server-url"
            type="url"
            inputmode="url"
            formControlName="url"
            autocomplete="url"
            autocapitalize="none"
            spellcheck="false"
            aria-describedby="server-url-hint"
            required
          />
          <p i18n class="dc-hint" id="server-url-hint">Por ejemplo, la dirección de tu red de casa.</p>
        </div>
        <div class="dc-field">
          <label i18n class="dc-label" for="server-alt-url">Dirección alternativa (opcional)</label>
          <input
            class="dc-input"
            id="server-alt-url"
            type="url"
            inputmode="url"
            formControlName="altUrl"
            autocomplete="off"
            autocapitalize="none"
            spellcheck="false"
            aria-describedby="server-alt-url-hint"
          />
          <p i18n class="dc-hint" id="server-alt-url-hint">Se usa cuando la principal no responde; por ejemplo, desde fuera de casa.</p>
        </div>
        <p i18n class="dc-hint">
          Si tu servidor usa un certificado de tu autoridad (perfil de red local), instala antes en el móvil el
          certificado de la autoridad: Ajustes, Seguridad, Cifrado y credenciales, Instalar un certificado, Certificado
          de CA.
        </p>
        <app-form-error [message]="error()" />
        @if (linked()) {
          <p i18n>Este móvil está vinculado a tu servidor actual. Desvincúlalo antes de cambiar de servidor.</p>
          <a i18n class="dc-touch underline" [routerLink]="unlinkPath()">Desvincular este móvil</a>
        }
        <button i18n class="dc-button dc-button-primary" type="submit" [disabled]="busy()">Conectar</button>
      </form>
    </app-auth-layout>
  `,
})
export class ServerPage {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly location = inject(BROWSER_LOCATION);
  private readonly current = inject(SHELL).serverUrls;
  private readonly session = inject(DeviceCloudSecurityStorage);

  private readonly auth = inject(AuthService);
  /** Just unlinked on the screen without a Session, which leads here. */
  protected readonly unlinked = inject(Router).currentNavigation()?.extras.state?.['unlinked'] === true;

  constructor() {
    const focus = injectFocus();
    if (this.unlinked) focus('h1');
  }

  protected readonly form = inject(NonNullableFormBuilder).group({
    url: [this.current[0] ?? ''],
    altUrl: [this.current[1] ?? ''],
  });
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);
  /** The app refused the change: the phone is linked. */
  protected readonly linked = signal(false);

  /** With a Session the three ways of unlinking are offered; without one, only this phone (Q148.2). */
  protected unlinkPath(): string {
    return this.auth.user() ? '/this-device/unlink' : '/setup/server/unlink';
  }

  protected async submit(): Promise<void> {
    if (this.busy()) return;
    const value = this.form.getRawValue();
    const url = value.url.trim();
    const altUrl = value.altUrl.trim();
    if (!url) {
      this.error.set({ text: $localize`Escribe la dirección principal del servidor`, details: [] });
      return;
    }
    this.error.set(null);
    this.linked.set(false);
    this.busy.set(true);
    try {
      await this.bridge.configureServer(altUrl ? { url, altUrl } : { url });
      const known = this.current.map(originOf);
      // With none of the addresses it had it is another server: its Session is not sent there. Otherwise it is noted
      // under one of them, so that removing the address it was issued at does not drop it.
      const kept = [url, ...(altUrl ? [altUrl] : [])].map(originOf).find((origin) => known.includes(origin));
      if (kept) this.session.moveTo(kept);
      else this.session.clear();
      // The whole page: the server is read before the application starts.
      this.location.assign('/');
    } catch (failure) {
      const code = bridgeErrorCode(failure);
      this.linked.set(code === 'server_change_requires_unlink');
      this.error.set({ text: describeBridgeError(code), details: [] });
      this.busy.set(false);
    }
  }
}
