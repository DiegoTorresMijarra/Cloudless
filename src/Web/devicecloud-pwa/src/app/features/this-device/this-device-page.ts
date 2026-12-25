import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DeviceStatus } from '../../shared/native/bridge';
import { AppUpdate } from './app-update';
import { BackupStatus } from './backup-status';
import { PhoneSettings } from './phone-settings';
import { PhoneUnavailable } from './phone-unavailable';
import { ThisPhone } from './this-phone';

/** «Este móvil» (`/this-device`, only in the Android app; pwa.md section 15.2): the state and the way to act on it. */
@Component({
  selector: 'app-this-device-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, PhoneUnavailable, BackupStatus, PhoneSettings, AppUpdate],
  providers: [ThisPhone],
  template: `
    <h1 i18n>Este móvil</h1>
    @let s = phone.situation();
    @switch (s.kind) {
      @case ('none') {
        <p i18n class="mt-4">Este móvil no está vinculado.</p>
        <a i18n class="dc-button dc-button-primary mt-4" routerLink="/this-device/link">Hacer copia de este móvil</a>
      }
      @case ('pending') {
        <p i18n class="dc-warning mt-4">Falta confirmar la vinculación.</p>
        <a i18n class="dc-button dc-button-primary mt-4" routerLink="/this-device/link">Terminar la vinculación</a>
      }
      @case ('outcome_unknown') {
        <p i18n class="dc-warning mt-4">No se sabe si el móvil quedó vinculado.</p>
        <a i18n class="dc-button dc-button-primary mt-4" routerLink="/this-device/link">Terminar la vinculación</a>
      }
      @case ('revoked') {
        <p i18n class="dc-warning mt-4">Este móvil se revocó.</p>
        <a i18n class="dc-button dc-button-primary mt-4" routerLink="/this-device/link">Vincular como Dispositivo nuevo</a>
      }
      @case ('relink_required') {
        <p class="mt-4 font-semibold">{{ s.status.deviceName }}</p>
        <p i18n class="dc-warning mt-2">Este móvil está pendiente de revincular: no hace copias hasta entonces.</p>
        <div class="mt-4 flex flex-wrap gap-3">
          <a i18n class="dc-button dc-button-primary" routerLink="/this-device/link">Revincular</a>
          <a i18n class="dc-button dc-button-secondary" routerLink="/this-device/unlink">Desvincular este móvil</a>
        </div>
      }
      @case ('linked') {
        <p class="mt-4 font-semibold">{{ s.status.deviceName }}</p>
        <p i18n class="dc-hint">Vinculado a tu cuenta.</p>
        @if (s.status.credentialState === 'credential_not_persisted') {
          <p i18n class="dc-warning mt-4">No se pudo guardar la credencial: libera espacio en el móvil.</p>
        }
        @if (s.status.credentialState === 'protocol_unsupported') {
          <p i18n class="dc-warning mt-4">Esta versión de la app no es compatible con el servidor: actualiza la app.</p>
        }
        <div class="mt-4 flex flex-wrap gap-3">
          <a i18n class="dc-button dc-button-primary" [routerLink]="['/devices', s.status.deviceId, 'jobs']">Ver las copias</a>
          <a i18n class="dc-button dc-button-secondary" routerLink="/this-device/unlink">Desvincular este móvil</a>
        </div>
        <app-backup-status [status]="s.status" />
        <app-phone-settings [status]="s.status" />
        <app-app-update [announced]="announcesUpdate(s.status)" />
      }
      @case ('unreadable') {
        <app-phone-unavailable [situation]="s" />
        <a i18n class="dc-button dc-button-secondary mt-4" routerLink="/this-device/unlink">Desvincular este móvil</a>
      }
      @default {
        <app-phone-unavailable [situation]="s" />
      }
    }
  `,
})
export class ThisDevicePage {
  protected readonly phone = inject(ThisPhone);

  protected announcesUpdate(status: DeviceStatus): boolean {
    return status.notices.some((notice) => notice.key === 'updateAvailable');
  }
}
