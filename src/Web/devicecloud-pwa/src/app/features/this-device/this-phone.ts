import { DestroyRef, Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { UserMessage, describeBridgeError, describeError } from '../../core/http/error-messages';
import { DeviceApi, DeviceSummary } from '../../shared/api/device-api';
import { DeviceStatus, bridgeErrorCode, bridgeErrorData, linkRejectionExistingDevice, linkRejectionRevoked } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';

/** What this phone is for the signed-in person: the plugin's state checked against their Devices on the server. */
export type Situation =
  | { readonly kind: 'loading' }
  | { readonly kind: 'bridge_error'; readonly code: string | null }
  /** `credentialState` omitted or `credential_unreadable`. */
  | { readonly kind: 'unreadable'; readonly status: DeviceStatus }
  | { readonly kind: 'none' }
  | { readonly kind: 'other_account' }
  /** Neither the plugin nor the server says whose phone this is: no action is offered. */
  | { readonly kind: 'unverified' }
  | { readonly kind: 'pending'; readonly status: DeviceStatus }
  /** `devices` is null when the list could not be read. */
  | { readonly kind: 'outcome_unknown'; readonly status: DeviceStatus; readonly devices: readonly DeviceSummary[] | null }
  | { readonly kind: 'revoked'; readonly status: DeviceStatus }
  | { readonly kind: 'relink_required'; readonly status: DeviceStatus }
  | { readonly kind: 'linked'; readonly status: DeviceStatus };

/** A failed operation, and what the screen can offer because of it. */
export interface Problem {
  readonly message: UserMessage;
  readonly code: string | null;
  /** The Device may still be active on the server: link to «Dispositivos». */
  readonly revokeInWeb: boolean;
  readonly deadCredential: boolean;
}

/**
 * State of «Este móvil» (issue 0247), one per page. It reads the plugin again on `statusChanged` and when the app comes
 * back to the front, and drops whatever answers after the Session it was asked in has ended.
 */
@Injectable()
export class ThisPhone {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly api = inject(DeviceApi);
  private readonly auth = inject(AuthService);
  readonly online = inject(ConnectivityService).online;

  readonly situation = signal<Situation>({ kind: 'loading' });
  readonly busy = signal(false);
  readonly problem = signal<Problem | null>(null);
  /** Grows when the Session ends: what was started before must neither go on nor be shown. */
  readonly session = signal(0);
  private reads = 0;
  private destroyed = false;

  constructor() {
    const offGone = this.auth.onPersonGone(() => {
      this.session.update((value) => value + 1);
      this.situation.set({ kind: 'loading' });
      this.problem.set(null);
      this.busy.set(false);
    });
    const userId = computed(() => this.auth.user()?.id ?? null);
    effect(() => {
      userId();
      this.online();
      untracked(() => void this.refresh());
    });
    const listener = this.bridge.addListener('statusChanged', () => void this.refresh());
    const onVisible = () => {
      if (document.visibilityState === 'visible') void this.refresh();
    };
    document.addEventListener('visibilitychange', onVisible);
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      offGone();
      document.removeEventListener('visibilitychange', onVisible);
      void listener.then((handle) => handle.remove()).catch(() => undefined);
    });
  }

  /** While an operation runs the screen stays as it is; it is read again when it ends. */
  async refresh(): Promise<void> {
    if (this.busy() || !this.auth.user()) return;
    const read = ++this.reads;
    const session = this.session();
    const next = await this.read();
    if (read === this.reads && session === this.session() && !this.destroyed) this.situation.set(next);
  }

  /**
   * One operation at a time (the plugin answers `cancelled_by_user` to a second one). `alive()` turns false once the
   * Session it started in has ended or the page is gone: check it after every `await`. `reword` replaces the text of
   * a failure whose usual one would not be true after what the operation had already done, and then nothing is left to
   * revoke in the web.
   */
  async run(operation: (alive: () => boolean) => Promise<void>, reword?: (code: string | null, existingDevice: boolean | null) => string | null): Promise<void> {
    if (this.busy()) return;
    const session = this.session();
    const alive = () => session === this.session() && !this.destroyed;
    this.busy.set(true);
    this.problem.set(null);
    try {
      await operation(alive);
    } catch (failure) {
      if (alive()) {
        const problem = problemOf(failure);
        const text = reword?.(problem.code, linkRejectionExistingDevice(failure));
        this.problem.set(text ? { ...problem, message: { text, details: [] }, revokeInWeb: false } : problem);
      }
    }
    if (!alive()) return;
    this.busy.set(false);
    await this.refresh();
  }

  private async read(): Promise<Situation> {
    let status: DeviceStatus;
    try {
      status = await this.bridge.getDeviceStatus();
    } catch (failure) {
      return { kind: 'bridge_error', code: bridgeErrorCode(failure) };
    }
    const state = status.credentialState;
    if (state === 'none') return { kind: 'none' };

    const needsList = status.deviceId !== undefined || state === 'link_outcome_unknown';
    const devices = needsList ? await this.myDevices() : null;
    const mine = devices?.find((device) => device.id === status.deviceId);
    if (!mine) {
      const owner = status.ownerUserName?.toLowerCase();
      if (owner !== undefined && owner !== this.auth.user()?.userName.toLowerCase()) return { kind: 'other_account' };
      if (status.deviceId !== undefined) {
        if (devices) return { kind: 'other_account' };
        if (owner === undefined) return { kind: 'unverified' };
      }
    }
    if (mine?.status === 'revoked') return { kind: 'revoked', status };
    if (state === 'link_pending_confirmation') return { kind: 'pending', status };
    if (state === 'link_outcome_unknown') return { kind: 'outcome_unknown', status, devices };
    if (state === undefined || state === 'credential_unreadable') return { kind: 'unreadable', status };
    if (state === 'relink_required' || mine?.status === 'relink_required') return { kind: 'relink_required', status };
    return { kind: 'linked', status };
  }

  private async myDevices(): Promise<DeviceSummary[] | null> {
    try {
      return await firstValueFrom(this.api.list({ includeRevoked: true }));
    } catch {
      return null;
    }
  }
}

function problemOf(failure: unknown): Problem {
  if (failure instanceof HttpErrorResponse) {
    const error = toApiError(failure);
    return { message: describeError(error), code: error.code, revokeInWeb: false, deadCredential: false };
  }
  const code = bridgeErrorCode(failure);
  const data = bridgeErrorData(failure);
  const dead = data?.credentialState === 'relink_required';
  const text = dead
    ? $localize`La credencial de este móvil ya no vale: revócalo desde la web o desvincula solo en este móvil`
    : describeBridgeError(code, data);
  return {
    message: { text, details: [] },
    code,
    revokeInWeb: dead || linkRejectionRevoked(failure) === false,
    deadCredential: dead,
  };
}
