import { pwaUrl } from './config';

/**
 * Test client of a Device (issue 0037): it redeems link codes and refresh tokens at /connect/token like the agent does
 * (identity.md 6.6), so the suite can link, relink and break a Device without a real one.
 */
const linkGrant = 'urn:devicecloud:params:oauth:grant-type:device_link_code';

export type Platform = 'android' | 'windows' | 'linux';

export interface DeviceTokens {
  device_id: string;
  refresh_token: string;
  access_token: string;
}

async function tokenEndpoint(fields: Record<string, string>): Promise<Response> {
  return fetch(`${pwaUrl}/connect/token`, {
    method: 'POST',
    headers: { 'content-type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({ client_id: 'devicecloud-agent', ...fields }),
  });
}

/** Redeems a link or relink code with the `device_link_code` grant. */
export async function redeemLinkCode(code: string, deviceName: string, platform: Platform = 'linux'): Promise<DeviceTokens> {
  const response = await tokenEndpoint({
    grant_type: linkGrant,
    scope: 'offline_access dc.api',
    link_code: code,
    device_name: deviceName,
    platform,
  });
  if (!response.ok) throw new Error(`redeeming the link code answered ${response.status}: ${await response.text()}`);
  return (await response.json()) as DeviceTokens;
}

export async function refresh(refreshToken: string): Promise<Response> {
  return tokenEndpoint({ grant_type: 'refresh_token', refresh_token: refreshToken });
}

async function refreshOk(refreshToken: string): Promise<DeviceTokens> {
  const response = await refresh(refreshToken);
  if (!response.ok) throw new Error(`the refresh answered ${response.status}: ${await response.text()}`);
  return (await response.json()) as DeviceTokens;
}

/** Issues a link code for the owner of `bearer` (POST /api/devices/link-codes). */
export async function issueLinkCode(bearer: string, deviceId?: string): Promise<string> {
  const response = await fetch(`${pwaUrl}/api/devices/link-codes`, {
    method: 'POST',
    headers: { 'content-type': 'application/json', authorization: `Bearer ${bearer}` },
    body: JSON.stringify(deviceId ? { deviceId } : {}),
  });
  if (response.status !== 201) throw new Error(`POST /api/devices/link-codes answered ${response.status}: ${await response.text()}`);
  return ((await response.json()) as { code: string }).code;
}

/** Links a new Device of the owner of `bearer`. */
export async function linkDevice(bearer: string, name: string, platform: Platform = 'linux'): Promise<DeviceTokens> {
  return redeemLinkCode(await issueLinkCode(bearer), name, platform);
}

/**
 * Leaves a linked Device in `relink_required` without waiting: R1 is rotated to R2, R1 is retried inside the grace of
 * `DeviceRefreshReuseLeeway` (a new chain), and then R2, already superseded, is reuse (DeviceCredentialFlowTests).
 */
export async function breakDevice(linked: DeviceTokens): Promise<void> {
  const r2 = (await refreshOk(linked.refresh_token)).refresh_token;
  await refreshOk(linked.refresh_token);
  const reuse = await refresh(r2);
  if (reuse.ok) throw new Error('the reuse of a superseded refresh token was accepted');
}

export async function revokeDevice(bearer: string, deviceId: string): Promise<void> {
  const response = await fetch(`${pwaUrl}/api/devices/${deviceId}/revoke`, { method: 'POST', headers: { authorization: `Bearer ${bearer}` } });
  if (response.status !== 204) throw new Error(`POST /api/devices/${deviceId}/revoke answered ${response.status}`);
}

export interface DeviceRow {
  id: string;
  name: string;
  status: string;
}

export async function listDevices(bearer: string): Promise<DeviceRow[]> {
  const response = await fetch(`${pwaUrl}/api/devices?includeRevoked=true`, { headers: { authorization: `Bearer ${bearer}` } });
  if (!response.ok) throw new Error(`GET /api/devices answered ${response.status}`);
  return (await response.json()) as DeviceRow[];
}
