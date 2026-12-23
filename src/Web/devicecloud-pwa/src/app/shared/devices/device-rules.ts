import { DeviceStatus, DeviceSummary } from '../../shared/api/device-api';

export const DEVICE_STATUS_LABELS: Readonly<Record<DeviceStatus, string>> = {
  active: $localize`Activo`,
  relink_required: $localize`Pendiente de revincular`,
  revoked: $localize`Revocado`,
};

export const PLATFORM_LABELS: Readonly<Record<string, string>> = {
  android: 'Android',
  windows: 'Windows',
  linux: 'Linux',
};

/** Warning next to «Revincular» (Q65): a relink code gives the whole `DeviceRoot`, and the reuse that caused it may be a theft. */
export const RELINK_THEFT_WARNING = $localize`Si sospechas un robo, revoca el Dispositivo en lugar de revincularlo`;

/** «Revincular» only in `relink_required` (Q34); the server answers `409 device_not_relink_required` otherwise. */
export function canRelink(device: DeviceSummary): boolean {
  return device.status === 'relink_required';
}

/**
 * «Este equipo no llegó a conectarse» only in `active` (Q69, issue 0135): it leaves the Device in `relink_required` so it can
 * be relinked; the server answers `409 device_not_active` otherwise. Only the owner may (the admin view hides it).
 */
export function canForceRelink(device: DeviceSummary): boolean {
  return device.status === 'active';
}

export function canRevoke(device: DeviceSummary): boolean {
  return device.status !== 'revoked';
}

export function canRename(device: DeviceSummary): boolean {
  return device.status !== 'revoked';
}

/** Devices that a new link code could leave abandoned if they are the same machine (identity.md 6.6, relink point 5). */
export function relinkPending(devices: readonly DeviceSummary[]): DeviceSummary[] {
  return devices.filter(canRelink);
}

/**
 * Local instant at which a link code expires. The lifetime is measured against the `Date` of the response that issued it,
 * so a local clock that is ahead or behind does not shorten or stretch the countdown.
 */
export function deadlineOf(code: { expiresAt: string; serverDate: string | null }, localNow: number): number {
  const expires = Date.parse(code.expiresAt);
  const serverNow = code.serverDate !== null ? Date.parse(code.serverDate) : Number.NaN;
  return Number.isNaN(serverNow) ? expires : localNow + (expires - serverNow);
}

/** `m:ss` of the time left, rounded down to the second; never negative. */
export function formatRemaining(ms: number): string {
  const seconds = Math.max(0, Math.floor(ms / 1000));
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}
