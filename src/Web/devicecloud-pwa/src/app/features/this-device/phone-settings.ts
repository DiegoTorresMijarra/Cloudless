import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { DeviceStatus } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { Button } from '../../shared/ui/button';
import { actionError } from '../../shared/native/action-error';
import { ThisPhone } from './this-phone';

/**
 * Battery and notifications of this phone (issue 0249, app-android.md sections 7.4 and 10). Nothing is asked for
 * unless the person presses its button.
 */
@Component({
  selector: 'app-phone-settings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <section class="dc-card mt-6" aria-labelledby="battery-title">
      <h2 i18n id="battery-title" class="text-lg font-semibold">Batería</h2>
      <div role="status" class="mt-2">
        @if (status().battery.optimizationExempt) {
          <p i18n>Sin restricciones de batería</p>
        } @else {
          <p i18n class="dc-warning">Optimización de batería activa: las copias pueden retrasarse</p>
        }
      </div>
      @if (status().battery.powerSaveOrIdle) {
        <p i18n class="dc-hint mt-1">El móvil está ahora en ahorro de energía o en reposo.</p>
      }
      @if (!status().battery.optimizationExempt) {
        <h3 i18n class="mt-3 font-semibold">Mejorar la puntualidad de las copias</h3>
        <p i18n class="dc-hint mt-1">Si quitas las restricciones de batería a esta app, las copias podrán usar la red con el móvil en reposo y seguir en primer plano; consume algo más de batería.</p>
        <button dcButton class="mt-2" type="button" [disabled]="busy()" (click)="requestBattery()" i18n>Quitar las restricciones de batería</button>
      }
    </section>
    <section class="dc-card mt-6" aria-labelledby="notifications-title">
      <h2 i18n id="notifications-title" class="text-lg font-semibold">Notificaciones</h2>
      <div role="status" class="mt-2">
        @if (status().notificationsAllowed) {
          <p i18n>Notificaciones permitidas</p>
        } @else {
          <p i18n class="dc-warning">Las notificaciones no están permitidas: las copias se hacen igual, pero no avisan.</p>
        }
      </div>
      <div class="mt-3 flex flex-wrap gap-3">
        @if (!status().notificationsAllowed) {
          <button dcButton type="button" [disabled]="busy()" (click)="requestNotifications()" i18n>Permitir notificaciones</button>
        }
        <button dcButton variant="secondary" type="button" [disabled]="busy()" (click)="openSettings()" i18n>Abrir los ajustes de notificaciones</button>
      </div>
    </section>
    @if (error(); as message) {
      <p role="alert" class="dc-alert mt-2">{{ message }}</p>
    }
  `,
})
export class PhoneSettings {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly phone = inject(ThisPhone);

  readonly status = input.required<DeviceStatus>();

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected requestBattery(): Promise<void> {
    return this.act(() => this.bridge.requestBatteryExemption());
  }

  protected requestNotifications(): Promise<void> {
    return this.act(() => this.bridge.requestNotificationPermission());
  }

  protected openSettings(): Promise<void> {
    return this.act(() => this.bridge.openNotificationSettings());
  }

  /** The bridge answers nothing about the choice: the phone is read again to see it. */
  private async act(operation: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await operation();
      await this.phone.refresh();
    } catch (failure) {
      this.error.set(actionError(failure));
    }
    this.busy.set(false);
  }
}
