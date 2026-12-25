import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { UserMessage, describeBridgeError } from '../../core/http/error-messages';
import { bridgeErrorCode, bridgeErrorData } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { AuthLayout } from '../../shared/ui/auth-layout';
import { Button } from '../../shared/ui/button';
import { FormError } from '../../shared/ui/form-error';

/**
 * «Desvincular este móvil» without a Session (`/setup/server/unlink`, Q148.2): only «Solo en este móvil», which asks
 * nothing of any server. It must not depend on anything that does.
 */
@Component({
  selector: 'app-unlink-local-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, AuthLayout, Button, FormError],
  template: `
    <app-auth-layout>
      <h1 i18n tabindex="-1">Desvincular este móvil</h1>
      @if (linked() === false) {
        <p i18n class="mt-4">Este móvil no está vinculado.</p>
        <a i18n class="dc-touch mt-2 underline" routerLink="/setup/server">Configurar el servidor</a>
      } @else if (linked()) {
        <p i18n class="mt-4">
          «Solo en este móvil» borra la credencial de este móvil sin avisar al servidor. En la web seguirá activo hasta que
          lo revoques en «Dispositivos».
        </p>
        @if (user()) {
          <p i18n class="dc-hint mt-2">
            «Revincular más tarde» y «Revocar» necesitan la Sesión de la cuenta del móvil: si es otra, cierra la Sesión e
            inicia sesión con la cuenta del móvil.
          </p>
        } @else {
          <p i18n class="dc-hint mt-2">«Revincular más tarde» y «Revocar» necesitan que inicies sesión.</p>
          <a i18n class="dc-touch mt-2 underline" routerLink="/login">Iniciar sesión</a>
        }
        <app-form-error class="mt-4 block" [message]="error()" />
        <button i18n dcButton class="mt-4" type="button" [disabled]="busy()" (click)="unlink()">
          Desvincular solo en este móvil
        </button>
      }
    </app-auth-layout>
  `,
})
export class UnlinkLocalPage {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly router = inject(Router);
  protected readonly user = inject(AuthService).user;

  /** Null until the phone answers. One that cannot say is taken as linked: this is the way out. */
  protected readonly linked = signal<boolean | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);

  constructor() {
    this.bridge.getDeviceStatus().then(
      (status) => this.linked.set(status.credentialState !== 'none'),
      () => this.linked.set(true),
    );
  }

  protected async unlink(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      await this.bridge.unlink({ mode: 'local' });
      await this.router.navigate(['/setup/server'], { state: { unlinked: true } });
    } catch (failure) {
      this.error.set({ text: describeBridgeError(bridgeErrorCode(failure), bridgeErrorData(failure)), details: [] });
      this.busy.set(false);
    }
  }
}
