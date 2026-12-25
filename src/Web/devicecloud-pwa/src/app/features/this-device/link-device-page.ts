import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { UserMessage } from '../../core/http/error-messages';
import { DeviceApi, DeviceSummary } from '../../shared/api/device-api';
import { RELINK_THEFT_WARNING } from '../../shared/devices/device-rules';
import { bridgeErrorCode } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { Button } from '../../shared/ui/button';
import { FormError } from '../../shared/ui/form-error';
import { injectFocus } from '../../shared/ui/focus';
import { DEVICE_NAME_MAX, cleanDeviceName, pluginDeviceName } from './device-name';
import { PhoneUnavailable } from './phone-unavailable';
import { proposedDeviceName } from './proposed-device-name';
import { ThisPhone } from './this-phone';

/** How recent a link has to be to mark that Device as the probable one after a lost response. */
const PROBABLE_WINDOW_MS = 15 * 60_000;

/** A rejected relink does not revoke: the Device waits for it as before (Q148.3). */
/** The words for a rejection; `relinking` is what the screen deduces when the plugin does not say (Q148.3). */
const rejected = (relinking: boolean) => (code: string | null, existingDevice: boolean | null) =>
  code === 'link_rejected' && (existingDevice ?? relinking)
    ? $localize`Cancelado: el móvil sigue pendiente de volver a vincularse. Puedes intentarlo de nuevo.`
    : null;

/** «Vincular este móvil» (`/this-device/link`): link, finish a link and relink (issue 0247). */
@Component({
  selector: 'app-link-device-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, RouterLink, Button, FormError, PhoneUnavailable],
  providers: [ThisPhone],
  template: `
    <h1 i18n tabindex="-1">Vincular este móvil</h1>
    <div role="status">
      @if (done(); as done) {
        <p class="mt-4">
          @if (done.relinked) {
            <ng-container i18n>El móvil está revinculado.</ng-container>
          } @else {
            <ng-container i18n>El móvil está vinculado.</ng-container>
          }
        </p>
      }
    </div>
    <app-form-error class="mt-4 block" [message]="nameError() ?? phone.problem()?.message ?? null" />
    @if (phone.problem()?.revokeInWeb) {
      <a i18n class="dc-touch mt-2 underline" routerLink="/devices">Revocarlo en «Dispositivos»</a>
    }
    @let s = phone.situation();
    @if (done(); as done) {
      <a i18n class="dc-button dc-button-primary mt-4" [routerLink]="['/devices', done.deviceId, 'jobs']">Crear la primera copia</a>
    } @else {
      @switch (s.kind) {
        @case ('none') {
          <p i18n class="dc-hint mt-4">El móvil quedará vinculado a tu cuenta para hacer copias. Android te pedirá que lo confirmes.</p>
        }
        @case ('pending') {
          <p i18n class="dc-warning mt-4">Falta confirmar la vinculación. No hace falta un código nuevo.</p>
          <button i18n dcButton class="mt-4" type="button" [disabled]="disabled()" (click)="finish(s.status.deviceName)">
            Terminar la vinculación
          </button>
        }
        @case ('outcome_unknown') {
          <p i18n class="dc-warning mt-4">No se sabe si el móvil quedó vinculado.</p>
          @if (s.devices === null) {
            <p i18n class="mt-4">No se han podido leer tus Dispositivos.</p>
            <button i18n dcButton variant="secondary" class="mt-4" type="button" (click)="phone.refresh()">Reintentar</button>
          } @else if (!asNew() && candidates().length > 0) {
            <fieldset class="mt-4 flex flex-col gap-2">
              <legend i18n class="dc-label">Si uno de estos Dispositivos es este móvil, elígelo</legend>
              @for (device of candidates(); track device.id) {
                <label class="dc-card dc-touch flex items-start gap-3">
                  <input type="radio" name="device" [value]="device.id" [checked]="chosen() === device.id" (change)="chosen.set(device.id)" />
                  <span>
                    <span class="font-semibold">{{ device.name }}</span>
                    @if (isProbable(device)) {
                      <span i18n class="ms-2 font-semibold">Probable</span>
                    }
                    <span i18n class="dc-hint block">Vinculado el {{ device.relinkedAt ?? device.linkedAt | date: 'short' }}</span>
                    @if (device.lastSeenAt) {
                      <span i18n class="dc-hint block">Última conexión: {{ device.lastSeenAt | date: 'short' }}</span>
                    } @else {
                      <span i18n class="dc-hint block">Sin conexiones todavía</span>
                    }
                  </span>
                </label>
              }
            </fieldset>
            <div class="mt-4 flex flex-wrap gap-3">
              <button i18n dcButton type="button" [disabled]="disabled() || !chosen()" (click)="takeOver()">Terminar la vinculación</button>
              <button i18n dcButton variant="secondary" type="button" [disabled]="phone.busy()" (click)="asNew.set(true)">
                No es ninguno de ellos
              </button>
            </div>
          }
        }
        @case ('revoked') {
          <p i18n class="dc-warning mt-4">Este móvil se revocó. Se puede vincular como un Dispositivo nuevo.</p>
        }
        @case ('relink_required') {
          @if (s.status.deviceId) {
            <p class="mt-4 font-semibold">{{ s.status.deviceName }}</p>
            <p class="dc-warning mt-2">{{ theftWarning }}</p>
            <button i18n dcButton class="mt-4" type="button" [disabled]="disabled()" (click)="relink(s.status.deviceId, s.status.deviceName)">
              Revincular
            </button>
          }
        }
        @case ('linked') {
          <p i18n class="mt-4">El móvil ya está vinculado.</p>
          <a i18n class="dc-touch mt-2 underline" routerLink="/this-device">Volver a «Este móvil»</a>
          @if (s.status.credentialState === 'credential_not_persisted') {
            <p i18n class="dc-warning mt-4">No se pudo guardar la credencial: libera espacio en el móvil.</p>
          }
        }
        @default {
          <app-phone-unavailable [situation]="s" />
        }
      }
      @if (offersNew()) {
        <form class="mt-4 flex flex-col gap-4" (submit)="linkNew($event)" novalidate [attr.aria-busy]="phone.busy()">
          <div class="dc-field">
            <label i18n class="dc-label" for="device-name">Nombre del Dispositivo</label>
            <input class="dc-input" id="device-name" type="text" autocomplete="off" required aria-describedby="device-name-hint" [value]="name()" (input)="typed.set($any($event.target).value)" />
            <p i18n class="dc-hint" id="device-name-hint">Hasta 60 caracteres. Las comillas se quitan.</p>
          </div>
          <button dcButton type="submit" [disabled]="disabled()">
            @if (s.kind === 'revoked') {
              <ng-container i18n>Vincular como Dispositivo nuevo</ng-container>
            } @else {
              <ng-container i18n>Vincular este móvil</ng-container>
            }
          </button>
        </form>
      }
    }
  `,
})
export class LinkDevicePage {
  protected readonly phone = inject(ThisPhone);
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly api = inject(DeviceApi);

  protected readonly theftWarning = RELINK_THEFT_WARNING;
  protected readonly done = signal<{ readonly deviceId: string; readonly relinked: boolean } | null>(null);
  protected readonly nameError = signal<UserMessage | null>(null);
  protected readonly typed = signal<string | null>(null);
  protected readonly chosen = signal<string | null>(null);
  protected readonly asNew = signal(false);
  /** Devices whose relink this page already forced, in case the list still says they are active. */
  private readonly forced = new Set<string>();

  private readonly status = computed(() => {
    const s = this.phone.situation();
    return 'status' in s ? s.status : null;
  });
  protected readonly name = computed(() => this.typed() ?? this.status()?.deviceName ?? proposedDeviceName(navigator.userAgent));
  protected readonly candidates = computed(() => {
    const s = this.phone.situation();
    if (s.kind !== 'outcome_unknown') return [];
    return (s.devices ?? []).filter((d) => d.platform === 'android' && (d.status === 'active' || d.status === 'relink_required'));
  });
  protected readonly offersNew = computed(() => {
    const s = this.phone.situation();
    if (s.kind === 'none' || s.kind === 'revoked') return true;
    if (s.kind === 'relink_required') return !s.status.deviceId;
    return s.kind === 'outcome_unknown' && s.devices !== null && (this.asNew() || this.candidates().length === 0);
  });
  protected readonly disabled = computed(() => this.phone.busy() || !this.phone.online());

  constructor() {
    const focus = injectFocus();
    // The form goes away with what was pressed in it.
    effect(() => {
      if (this.done()) focus('h1');
    });
    // Nothing typed, chosen or achieved in a Session is shown in the next one.
    effect(() => {
      this.phone.session();
      untracked(() => {
        this.done.set(null);
        this.nameError.set(null);
        this.typed.set(null);
        this.chosen.set(null);
        this.asNew.set(false);
        this.forced.clear();
      });
    });
  }

  protected isProbable(device: DeviceSummary): boolean {
    return pluginDeviceName(device.name) === pluginDeviceName(this.name()) && Date.now() - Date.parse(device.relinkedAt ?? device.linkedAt) < PROBABLE_WINDOW_MS;
  }

  protected linkNew(event: Event): void {
    event.preventDefault();
    const deviceName = cleanDeviceName(this.name());
    const length = [...deviceName].length;
    if (length < 1 || length > DEVICE_NAME_MAX || /\p{Cc}/u.test(this.name().trim())) {
      this.nameError.set({ text: $localize`El nombre del Dispositivo debe tener entre 1 y 60 caracteres`, details: [] });
      return;
    }
    this.start((alive) => this.linkWithCode(alive, deviceName), rejected(false));
  }

  protected relink(deviceId: string, deviceName: string | undefined): void {
    const name = deviceName ?? this.name();
    this.start((alive) => this.linkWithCode(alive, name, deviceId), rejected(true));
  }

  /** The exchange was done: the plugin only asks for the confirmation again. */
  protected finish(deviceName: string | undefined): void {
    const name = deviceName ?? this.name();
    this.start(async (alive) => {
      const { deviceId } = await this.bridge.link({ code: '', deviceName: name });
      if (alive()) this.done.set({ deviceId, relinked: false });
    }, rejected(false));
  }

  /** After a lost response: the Device the person chose gets a new credential. */
  protected takeOver(): void {
    const device = this.candidates().find((d) => d.id === this.chosen());
    if (!device) return;
    // Once forced, rejecting the confirmation does not undo it: the old credential is already gone.
    const reword = (code: string | null, existingDevice: boolean | null) =>
      code === 'cancelled_by_user' && this.forced.has(device.id)
        ? $localize`Cancelado, pero el Dispositivo ya necesita revincularse: vuelve a pulsar «Terminar la vinculación»`
        : rejected(true)(code, existingDevice);
    this.start(async (alive) => {
      if (device.status !== 'relink_required' && !this.forced.has(device.id)) {
        try {
          await firstValueFrom(this.api.forceRelink(device.id));
        } catch (failure) {
          // Already waiting to be relinked: that is what was wanted.
          if (!(failure instanceof HttpErrorResponse) || toApiError(failure).code !== 'device_not_active') throw failure;
        }
        this.forced.add(device.id);
      }
      // For the person this finishes a link, even if the server sees a relink.
      if (alive()) await this.linkWithCode(alive, device.name, device.id, false);
    }, reword);
  }

  private start(
    operation: (alive: () => boolean) => Promise<void>,
    reword?: (code: string | null, existingDevice: boolean | null) => string | null,
  ): void {
    this.nameError.set(null);
    void this.phone.run(operation, reword);
  }

  /**
   * The code is asked right before using it and lives only in this call. An `invalid_grant` gets one new code, without
   * the person having to do anything; a second one is shown.
   */
  private async linkWithCode(alive: () => boolean, deviceName: string, relinkOf?: string, relinked = relinkOf !== undefined): Promise<void> {
    for (let attempt = 1; ; attempt++) {
      const { code } = await firstValueFrom(relinkOf ? this.api.issueLinkCode(relinkOf) : this.api.issueLinkCode());
      if (!alive()) return;
      try {
        const { deviceId } = await this.bridge.link({ code, deviceName, ...(relinkOf && { relinkDeviceId: relinkOf }) });
        if (alive()) this.done.set({ deviceId, relinked });
        return;
      } catch (failure) {
        if (attempt > 1 || bridgeErrorCode(failure) !== 'invalid_grant' || !alive()) throw failure;
      }
    }
  }
}
