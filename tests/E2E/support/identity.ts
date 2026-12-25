import { execFileSync } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { pwaUrl } from './config';

/**
 * Identity helpers of the suite (issue 0035). Everything goes through the PWA origin (the Host serves both), as the
 * browser does. The superadmin is created once by the `setup` project (specs/primer-arranque.setup.ts).
 */
export const superadmin = {
  userName: process.env.E2E_SUPERADMIN_USER ?? 'e2e-superadmin',
  displayName: 'Superadmin E2E',
  password: process.env.E2E_SUPERADMIN_PASSWORD ?? 'Caballo-correcto-grapa-2026',
};

/** Password that satisfies the policy (12 to 128 characters), shared by the users the suite creates. */
export const userPassword = 'Bateria-correcta-grapa-2026';

/** Name of the server container of the e2e compose project (stack.sh, project devicecloud-e2e). */
export const serverContainer = process.env.E2E_SERVER_CONTAINER ?? 'devicecloud-e2e-devicecloud-server-1';

export type Role = 'user' | 'admin' | 'superadmin';

export interface CreatedUser {
  id: string;
  userName: string;
  displayName: string;
  invitationUrl: string;
}

export async function setupRequired(): Promise<boolean> {
  const response = await fetch(`${pwaUrl}/api/setup/status`);
  if (!response.ok) throw new Error(`GET /api/setup/status answered ${response.status}`);
  return ((await response.json()) as { setupRequired: boolean }).setupRequired;
}

/** The last installation code the server wrote to its standard output (identity.md, first start). */
export function installationCodeFromLogs(): string {
  const logs = execFileSync('docker', ['logs', serverContainer], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
  const codes = [...logs.matchAll(/Installation code: ([0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{4})/g)].map((m) => m[1]);
  if (codes.length === 0) throw new Error(`No installation code in the logs of ${serverContainer}`);
  return codes[codes.length - 1];
}

/** Unique, valid user name ([A-Za-z0-9._-], 3 to 64 characters). */
export function uniqueUserName(prefix: string): string {
  return `${prefix}-${Date.now().toString(36)}-${randomBytes(3).toString('hex')}`;
}

/**
 * Bearer token of a user obtained like the PWA does: password login (cookie), Authorization Code with PKCE and token
 * redemption. Used to prepare data through the API, never to drive the browser.
 */
export async function accessTokenFor(userName: string, password: string): Promise<string> {
  const login = await fetch(`${pwaUrl}/api/auth/login`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ userName, password }),
  });
  if (login.status !== 204) throw new Error(`login of ${userName} answered ${login.status}`);
  const cookie = login.headers
    .getSetCookie()
    .map((c) => c.split(';')[0])
    .join('; ');

  const verifier = randomBytes(32).toString('base64url');
  const challenge = createHash('sha256').update(verifier).digest('base64url');
  const redirectUri = `${pwaUrl}/auth/callback`;
  const authorize = new URL(`${pwaUrl}/connect/authorize`);
  authorize.search = new URLSearchParams({
    client_id: 'devicecloud-pwa',
    redirect_uri: redirectUri,
    response_type: 'code',
    scope: 'openid profile offline_access dc.api',
    code_challenge: challenge,
    code_challenge_method: 'S256',
    state: randomBytes(8).toString('hex'),
  }).toString();
  const redirect = await fetch(authorize, { headers: { cookie }, redirect: 'manual' });
  const location = redirect.headers.get('location');
  const code = location ? new URL(location, pwaUrl).searchParams.get('code') : null;
  if (!code) throw new Error(`/connect/authorize answered ${redirect.status} without a code (${location ?? 'no Location'})`);

  const token = await fetch(`${pwaUrl}/connect/token`, {
    method: 'POST',
    headers: { 'content-type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({
      grant_type: 'authorization_code',
      client_id: 'devicecloud-pwa',
      code,
      redirect_uri: redirectUri,
      code_verifier: verifier,
    }),
  });
  if (!token.ok) throw new Error(`/connect/token answered ${token.status}: ${await token.text()}`);
  return ((await token.json()) as { access_token: string }).access_token;
}

/** Creates a user in PendingActivation through POST /api/admin/users, as the superadmin. */
export async function createUser(role: Role = 'user', prefix = 'e2e', display?: string): Promise<CreatedUser> {
  const bearer = await accessTokenFor(superadmin.userName, superadmin.password);
  const userName = uniqueUserName(prefix);
  const displayName = display ?? `Usuario ${userName}`;
  const response = await fetch(`${pwaUrl}/api/admin/users`, {
    method: 'POST',
    headers: { 'content-type': 'application/json', authorization: `Bearer ${bearer}` },
    body: JSON.stringify({ userName, displayName, role }),
  });
  if (response.status !== 201) throw new Error(`POST /api/admin/users answered ${response.status}: ${await response.text()}`);
  const body = (await response.json()) as { user: { id: string }; invitationUrl: string };
  return { id: body.user.id, userName, displayName, invitationUrl: body.invitationUrl };
}

/** Token of an invitation link (`{PublicUrl}/invitation#<token>`). */
export function invitationToken(invitationUrl: string): string {
  return new URL(invitationUrl).hash.slice(1);
}

export async function acceptInvitation(invitationUrl: string, password = userPassword): Promise<void> {
  const response = await fetch(`${pwaUrl}/api/invitations/accept`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ token: invitationToken(invitationUrl), password }),
  });
  if (!response.ok) throw new Error(`POST /api/invitations/accept answered ${response.status}: ${await response.text()}`);
}

/** A user in Active with {@link userPassword}. */
export async function createActiveUser(role: Role = 'user', prefix = 'e2e', display?: string): Promise<CreatedUser> {
  const user = await createUser(role, prefix, display);
  await acceptInvitation(user.invitationUrl);
  return user;
}
