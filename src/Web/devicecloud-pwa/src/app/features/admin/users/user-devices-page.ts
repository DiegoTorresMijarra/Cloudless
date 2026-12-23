import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiError, toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { DeviceApi, DeviceSummary } from '../../../shared/api/device-api';
import { UserAdminApi } from '../../../shared/api/user-admin-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { FormError } from '../../../shared/ui/form-error';
import { DeviceList } from '../../../shared/devices/device-list';

/**
 * `/admin/users/:id/devices`: the Devices of a user for admin and superadmin (issue 0037, Q19). They can only be revoked:
 * a link or relink code is only issued to the owner (identity.md 6.6). The server decides who is manageable.
 */
@Component({
  selector: 'app-user-devices-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, FormError, DeviceList],
  template: `
    <p><a i18n [routerLink]="['/admin/users', id()]">Volver a {{ displayName() ?? accountFallback }}</a></p>
    <h1 class="mt-2">{{ title() }}</h1>

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }
    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    @if (devices(); as devices) {
      <section class="mt-6" aria-labelledby="user-devices-title">
        <h2 i18n id="user-devices-title">Dispositivos vinculados</h2>
        <div class="mt-4">
          <app-device-list
            [devices]="devices"
            [owner]="false"
            [busy]="busy()"
            emptyText="Esta cuenta no tiene Dispositivos vinculados."
            (revoke)="revoke($event)"
          />
        </div>
      </section>
    }
  `,
})
export class UserDevicesPage {
  protected readonly accountFallback = $localize`la cuenta`;
  private readonly api = inject(DeviceApi);
  private readonly users = inject(UserAdminApi);
  private readonly dialogs = inject(AppDialogs);

  protected readonly id = signal('');
  protected readonly displayName = signal<string | null>(null);
  protected readonly title = signal($localize`Dispositivos`);
  protected readonly devices = signal<readonly DeviceSummary[] | null>(null);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);

  constructor() {
    const subscription = inject(ActivatedRoute).paramMap.subscribe((params) => {
      this.id.set(params.get('id') ?? '');
      this.devices.set(null);
      this.status.set(null);
      this.error.set(null);
      void this.loadUser();
      void this.load();
    });
    inject(DestroyRef).onDestroy(() => subscription.unsubscribe());
  }

  protected async revoke(device: DeviceSummary): Promise<void> {
    if (this.busy()) return;
    const confirmed = await this.dialogs.confirm({
      title: $localize`¿Revocar «${device.name}»?`,
      message: $localize`El Dispositivo dejará de poder conectarse con el servidor. Para volver a usarlo, su dueño tendrá que vincularlo como un Dispositivo nuevo.`,
      confirmLabel: $localize`Revocar`,
    });
    if (!confirmed) return;
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    let failure: ApiError | null = null;
    try {
      await firstValueFrom(this.api.revoke(device.id), { defaultValue: undefined });
    } catch (error) {
      failure = toApiError(error);
      this.error.set(describeError(failure));
    } finally {
      this.busy.set(false);
    }
    if (failure !== null && failure.status !== 404 && failure.status !== 409) return;
    await this.load();
    if (failure === null && this.error() === null) this.status.set($localize`Dispositivo revocado`);
  }

  private async loadUser(): Promise<void> {
    try {
      const user = await firstValueFrom(this.users.get(this.id()));
      this.displayName.set(user.displayName);
      this.title.set($localize`Dispositivos de ${user.displayName}`);
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }

  private async load(): Promise<void> {
    try {
      this.devices.set(await firstValueFrom(this.api.list({ userId: this.id(), includeRevoked: true })));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
