import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { ApiError, toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { AuthService } from '../../core/auth/auth.service';
import { samePerson } from '../../core/auth/same-person';
import { DeviceApi, DeviceSummary, IssuedLinkCode } from '../../shared/api/device-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { FormError } from '../../shared/ui/form-error';
import { DeviceList, DeviceRename } from '../../shared/devices/device-list';
import { relinkPending } from '../../shared/devices/device-rules';
import { LinkCodePanel } from './link-code-panel';

interface ShownCode {
  readonly code: IssuedLinkCode;
  /** The Device being relinked, or null for a new one. */
  readonly device: DeviceSummary | null;
}

/**
 * `/devices`: the user's own Devices (issue 0037). Links a new one with a single-use code, relinks one in
 * `relink_required` (Q34, with the theft warning of Q65), forces the relink of an `active` one whose agent never connected
 * (Q69, issue 0135), renames and revokes. A 404 or 409 of an action means the list
 * is stale (another tab, the Device itself): the message is shown and the list is reloaded.
 */
@Component({
  selector: 'app-devices-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DeviceList, FormError, LinkCodePanel, RouterLink],
  template: `
    <h1 i18n>Dispositivos</h1>
    <p i18n class="dc-hint mt-1">Los equipos y móviles que hacen copias en Device Cloud. Para añadir uno, genera un código y escríbelo en la app del Dispositivo.</p>
    <p class="mt-2"><a routerLink="/devices/install" class="underline" i18n>Instalar el agente</a></p>

    <div class="mt-4 flex flex-wrap gap-3">
      <button i18n class="dc-button dc-button-primary" type="button" [disabled]="busy()" (click)="link()">Vincular dispositivo</button>
      <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" (click)="refresh()">Actualizar la lista</button>
    </div>

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }
    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    @if (shown(); as shown) {
      <div class="mt-4">
        <app-link-code-panel [code]="shown.code" [deviceName]="shown.device?.name ?? null" (regenerate)="regenerate()" (dismiss)="shown$.set(null)" />
      </div>
    }

    <section class="mt-6" aria-labelledby="devices-list-title">
      <h2 i18n id="devices-list-title">Tus Dispositivos</h2>
      <div class="mt-4">
        <app-device-list [devices]="devices()" [busy]="busy()" (relink)="relink($event)" (forceRelink)="forceRelink($event)" (revoke)="revoke($event)" (rename)="rename($event)" />
      </div>
    </section>
  `,
})
export class DevicesPage {
  private readonly api = inject(DeviceApi);
  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);

  protected readonly devices = signal<readonly DeviceSummary[]>([]);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly shown$ = signal<ShownCode | null>(null);
  protected readonly shown = this.shown$.asReadonly();

  constructor() {
    void this.load();
  }

  protected async refresh(): Promise<void> {
    this.status.set(null);
    this.error.set(null);
    await this.load();
  }

  /** A new code. If some Device waits for a relink, it may be the same machine: suggest «Revincular» first. */
  protected async link(): Promise<void> {
    const pending = relinkPending(this.devices());
    if (pending.length > 0) {
      const names = pending.map((d) => `«${d.name}»`).join(', ');
      const confirmed = await this.dialogs.confirm({
        title: $localize`¿Vincular un Dispositivo nuevo?`,
        message:
          pending.length === 1
            ? $localize`${names} está pendiente de revincular. Si vas a conectar ese mismo equipo, usa «Revincular» en su fila: un código nuevo crearía otro Dispositivo.`
            : $localize`${names} están pendientes de revincular. Si vas a conectar uno de esos equipos, usa «Revincular» en su fila: un código nuevo crearía otro Dispositivo.`,
        confirmLabel: $localize`Generar un código nuevo`,
      });
      if (!confirmed) return;
    }
    await this.issue(null);
  }

  protected relink(device: DeviceSummary): Promise<void> {
    return this.issue(device);
  }

  protected regenerate(): Promise<void> {
    return this.issue(this.shown()?.device ?? null);
  }

  /**
   * «Este equipo no llegó a conectarse» (Q69, issue 0135): the agent lost the response of the redemption, so the Device is
   * `active` with a credential nobody has. It goes to `relink_required` and the row offers «Revincular».
   */
  protected async forceRelink(device: DeviceSummary): Promise<void> {
    const confirmed = await this.dialogs.confirm({
      title: $localize`¿«${device.name}» no llegó a conectarse?`,
      message:
        $localize`El Dispositivo pasará a pendiente de revincular y podrás generar un código para revincularlo. Si su agente sí llegó a conectarse, dejará de funcionar hasta que lo revincules.`,
      confirmLabel: $localize`Pasar a pendiente de revincular`,
    });
    if (!confirmed) return;
    if ((await this.call(this.api.forceRelink(device.id))) === null) return;
    await this.reloadAnnouncing($localize`«${device.name}» está pendiente de revincular`);
  }

  protected async revoke(device: DeviceSummary): Promise<void> {
    const confirmed = await this.dialogs.confirm({
      title: $localize`¿Revocar «${device.name}»?`,
      message: $localize`El Dispositivo dejará de poder conectarse con el servidor. Para volver a usarlo tendrás que vincularlo como un Dispositivo nuevo.`,
      confirmLabel: $localize`Revocar`,
    });
    if (!confirmed) return;
    const done = await this.call(this.api.revoke(device.id));
    if (done === null) return;
    if (this.shown()?.device?.id === device.id) this.shown$.set(null);
    await this.reloadAnnouncing($localize`Dispositivo revocado`);
  }

  protected async rename({ device, name }: DeviceRename): Promise<void> {
    const trimmed = name.trim();
    if (trimmed === '') {
      this.status.set(null);
      this.error.set({ text: $localize`Escribe un nombre para el Dispositivo`, details: [] });
      return;
    }
    if ((await this.call(this.api.rename(device.id, trimmed))) === null) return;
    await this.reloadAnnouncing($localize`Dispositivo renombrado`);
  }

  private async issue(device: DeviceSummary | null): Promise<void> {
    const stillThere = samePerson(this.auth);
    const result = await this.call(this.api.issueLinkCode(device?.id));
    if (!stillThere()) return;
    if (result === null) {
      this.shown$.set(null);
      return;
    }
    this.shown$.set({ code: result.value, device });
  }

  private async reloadAnnouncing(done: string): Promise<void> {
    await this.load();
    if (this.error() === null) this.status.set(done);
  }

  /** `null` when it failed (the message is already shown, and a stale list reloaded) or another action was running. */
  private async call<T>(action: Observable<T>): Promise<{ value: T } | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    let failure: ApiError | null = null;
    try {
      return { value: await firstValueFrom(action, { defaultValue: undefined as T }) };
    } catch (error) {
      failure = toApiError(error);
      this.error.set(describeError(failure));
      return null;
    } finally {
      this.busy.set(false);
      if (failure !== null && (failure.status === 404 || failure.status === 409)) await this.load();
    }
  }

  private async load(): Promise<void> {
    try {
      this.devices.set(await firstValueFrom(this.api.list({ includeRevoked: true })));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
