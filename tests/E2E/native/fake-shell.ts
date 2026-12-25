import { expect, test as base, type Page, type Route } from '@playwright/test';
import { createHash, generateKeyPairSync, sign } from 'node:crypto';
import { existsSync, readFileSync } from 'node:fs';
import { extname, join, resolve } from 'node:path';

const DIST = resolve(__dirname, '../../../src/Web/devicecloud-pwa/dist-android/browser');
export const APP = 'https://localhost';
export const SERVER = 'https://nas.local:8443';
const TYPES: Record<string, string> = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml' };
const ISSUER = `${SERVER}/`;
const USERS = {
  ana: { id: '00000000-0000-0000-0000-000000000001', userName: 'ana', displayName: 'Ana Pérez', role: 'user', principalType: 'user' },
  luis: { id: '00000000-0000-0000-0000-000000000002', userName: 'luis', displayName: 'Luis Gil', role: 'user', principalType: 'user' },
  lucia: { id: '00000000-0000-0000-0000-000000000003', userName: 'lucia', displayName: 'Lucía Sanz', role: 'user', principalType: 'user' },
};

const SHELL_CSP = resolve(
  __dirname,
  '../../../src/Web/devicecloud-pwa/android/devicecloud-backup/src/main/java/app/devicecloud/backup/bridge/ContentSecurityPolicy.kt',
);

/**
 * The CSP the shell puts on every response of the app, read from `ContentSecurityPolicy.build`: the directives live in
 * one place. It throws if the Kotlin code stops being a plain list joined with "; ". There is no inline bridge script
 * here (the fake bridge is injected by Playwright), so `$script` is empty.
 */
export function shellCsp(serverUrls: string[]): string {
  const source = readFileSync(SHELL_CSP, 'utf8').replace(/\r\n/g, '\n');
  const list = /return listOf\(\n([\s\S]*?)\n\s*\)\.joinToString\("; "\)\n {4}\}/.exec(source)?.[1];
  if (!list) throw new Error('ContentSecurityPolicy.build changed: update shellCsp');
  const servers = [...new Set(serverUrls.map((url) => new URL(url).origin))].map((origin) => ` ${origin}`).join('');
  const policy = [...list.matchAll(/"([^"]*)"/g)].map((match) => match[1].replace('$script', '').replace('$servers', servers)).join('; ');
  if (policy.includes('$')) throw new Error('ContentSecurityPolicy.build has a variable shellCsp does not know');
  return policy;
}

/** Every spec of the app fails on a CSP violation, an uncaught exception or a console error. */
export const test = base.extend<{ cleanConsole: void }>({
  cleanConsole: [
    async ({ page }, use) => {
      const errors: string[] = [];
      page.on('console', (message) => {
        // The aborted requests of the tests without network are the only errors expected.
        if (message.type() === 'error' && !message.text().includes('net::ERR_INTERNET_DISCONNECTED')) errors.push(message.text());
      });
      page.on('pageerror', (error) => errors.push(error.message));
      await page.addInitScript(() =>
        document.addEventListener('securitypolicyviolation', (event) => console.error(`CSP ${event.violatedDirective} ${event.blockedURI}`)),
      );
      await use();
      expect(errors).toEqual([]);
    },
    { auto: true },
  ],
});

export function skipWithoutBundle(): void {
  test.skip(!existsSync(join(DIST, 'index.html')), 'No hay build "android" de la PWA (npx ng build --configuration android)');
}

export const config = (serverUrls: string[]) => ({ configured: serverUrls.length > 0, serverUrls, appVersion: '1.0.0', versionCode: 1 });

export interface Bridge {
  /** Answer of `getShellConfig`, or the `code` it fails with. */
  readonly config?: ReturnType<typeof config>;
  readonly failure?: string;
  /** An APK older than the PWA: the update methods do not exist. */
  readonly withoutUpdates?: boolean;
}

/** What the fake server and the fake sign-in screen do; the tests change it on the fly. */
export interface FakeServer {
  /** What happens on the isolated screen. */
  screen: 'approve' | 'cancel' | 'wrong_state' | 'hang';
  /** Who signs in on it. */
  user: keyof typeof USERS;
  offline: boolean;
  readonly tokenRequests: URLSearchParams[];
  /** The Devices of everybody; `/api/devices` answers those of the signed-in user. */
  devices: FakeDevice[];
  /** Jobs and Runs as the backup API answers them. */
  jobs: object[];
  runs: object[];
  /** Bodies of the Jobs saved with `PUT`. */
  readonly savedJobs: { sources: object[]; deleteMode: string }[];
}

export interface FakeDevice {
  id: string;
  userId: string;
  name: string;
  platform: 'android';
  status: 'active' | 'relink_required' | 'revoked';
  linkedAt: string;
  relinkedAt: string | null;
  lastSeenAt: string | null;
  revokedAt: string | null;
}

/** A Device of `lucia` on the fake server. */
export function fakeDevice(id: string, name: string, over: Partial<FakeDevice> = {}): FakeDevice {
  const linkedAt = new Date(Date.now() - 3 * 24 * 3600_000).toISOString();
  return { id, userId: USERS.lucia.id, name, platform: 'android', status: 'active', linkedAt, relinkedAt: null, lastSeenAt: null, revokedAt: null, ...over };
}

/** The native side of the phone: what `getDeviceStatus` says and how `link` ends. */
export interface FakePhone {
  status: {
    credentialState: string;
    deviceId?: string;
    deviceName?: string;
    ownerUserName?: string;
    ownerDisplayName?: string;
    jobs?: object[];
    notices?: object[];
    battery?: { optimizationExempt: boolean; powerSaveOrIdle: boolean };
    notificationsAllowed?: boolean;
  };
  /** What the system selectors and permission dialogs answer; a `code` is a rejection. */
  pickers: {
    folder: { clientPath: string; displayName: string; local: boolean } | { code: string };
    document: { clientPath: string; displayName: string } | { code: string };
    media: { missingPermissions: string[]; blocked: boolean };
    allFiles: { granted: boolean; available: boolean };
  };
  /** The answer of the person to the system dialog of the battery. */
  battery: 'accept' | 'reject';
  /** `accept`/`reject` the native confirmation, or lose the response of the exchange. */
  link: 'accept' | 'reject' | 'lost';
  update: {
    /** What the server offers; none means up to date. */
    offer?: { version: string; sizeBytes: number };
    downloaded: boolean;
    /** The code `downloadUpdate`/`installUpdate` reject with, once; `hang` never answers the download. */
    download?: 'update_hash_mismatch' | 'update_signature_mismatch' | 'network' | 'hang';
    install?: 'cancelled_by_user' | 'unknown_sources_not_allowed';
    /** Calls of `installUpdate` that reached the system installer. */
    installs: number;
  };
}

/**
 * Serves the bundle as the Capacitor WebView does, answers for the server (OpenID Connect included) and fakes the
 * native bridge, recording what goes to both. The app is served with the CSP of the shell; it does not exercise the
 * Kotlin plugin.
 */
export async function launch(page: Page, bridge: Bridge) {
  const requests: { url: string; headers: Record<string, string> }[] = [];
  const calls: { method: string; options: unknown }[] = [];
  const server: FakeServer = { screen: 'approve', user: 'ana', offline: false, tokenRequests: [], devices: [], jobs: [], runs: [], savedJobs: [] };
  const phone: FakePhone = { status: { credentialState: 'none' }, battery: 'accept', link: 'accept', update: { downloaded: false, installs: 0 },
    pickers: {
      folder: { code: 'cancelled_by_user' },
      document: { code: 'cancelled_by_user' },
      media: { missingPermissions: [], blocked: false },
      allFiles: { granted: false, available: true },
    },
  };
  /** Link codes issued and not used: the Device to relink, or null for a new one. */
  const linkCodes = new Map<string, string | null>();
  let linked = 0;

  const linkPhone = ({ code, deviceName, relinkDeviceId }: { code: string; deviceName: string; relinkDeviceId?: string }) => {
    if (!linkCodes.has(code)) return { code: 'invalid_grant' };
    const id = linkCodes.get(code) ?? `dev-new-${++linked}`;
    linkCodes.delete(code);
    // A rejected relink leaves the Device pending, it does not revoke it (Q148.3).
    const existingDevice = relinkDeviceId !== undefined;
    if (phone.link === 'reject') return { code: 'link_rejected', data: { revoked: !existingDevice, existingDevice } };
    const user = USERS[server.user];
    const old = server.devices.find((d) => d.id === id);
    const now = new Date().toISOString();
    if (old) Object.assign(old, { status: 'active', relinkedAt: now });
    else server.devices.push(fakeDevice(id, deviceName, { userId: user.id, linkedAt: now }));
    if (phone.link === 'lost') {
      phone.link = 'accept';
      phone.status = { credentialState: 'link_outcome_unknown' };
      return { code: 'link_outcome_unknown' };
    }
    phone.status = { credentialState: 'active', deviceId: id, deviceName, ownerUserName: user.userName, ownerDisplayName: user.displayName };
    return undefined;
  };

  const updatePhone = (method: string) => {
    const update = phone.update;
    const code = method === 'downloadUpdate' ? update.download : method === 'installUpdate' ? update.install : undefined;
    if (code === 'hang') return 'hang';
    if (code) {
      if (method === 'downloadUpdate') update.download = undefined;
      else update.install = undefined;
      return { error: { code } };
    }
    if (method === 'downloadUpdate') update.downloaded = true;
    if (method === 'installUpdate') update.installs++;
    return { value: { installedVersion: '1.0.0', downloaded: update.downloaded, available: update.offer } };
  };

  const unlinkPhone = ({ mode }: { mode: string }) => {
    const device = server.devices.find((d) => d.id === phone.status.deviceId);
    if (mode !== 'local') {
      if (server.offline) return { code: 'network' };
      if (device) device.status = mode === 'revoke' ? 'revoked' : 'relink_required';
    }
    phone.status = { credentialState: 'none' };
    return undefined;
  };
  const { publicKey, privateKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
  let nonce = '';
  let codes = 0;

  const idToken = (accessToken: string) => {
    const part = (value: object) => Buffer.from(JSON.stringify(value)).toString('base64url');
    const now = Math.floor(Date.now() / 1000);
    const atHash = createHash('sha256').update(accessToken).digest().subarray(0, 16).toString('base64url');
    const claims = { iss: ISSUER, aud: 'devicecloud-android', sub: USERS[server.user].id, nonce, at_hash: atHash, iat: now, exp: now + 600 };
    const data = `${part({ alg: 'RS256', typ: 'JWT', kid: 'k1' })}.${part(claims)}`;
    return `${data}.${sign('RSA-SHA256', Buffer.from(data), privateKey).toString('base64url')}`;
  };

  const answer = (route: Route): Promise<void> => {
    const headers = { 'Access-Control-Allow-Origin': APP, 'Access-Control-Allow-Headers': 'Authorization, Content-Type' };
    const json = (body: unknown) => route.fulfill({ headers, json: body });
    switch (new URL(route.request().url()).pathname) {
      case '/api/setup/status':
        return json({ completed: true });
      case '/.well-known/openid-configuration':
        return json({
          issuer: ISSUER,
          authorization_endpoint: `${SERVER}/connect/authorize`,
          token_endpoint: `${SERVER}/connect/token`,
          jwks_uri: `${SERVER}/.well-known/jwks`,
        });
      case '/.well-known/jwks':
        return json({ keys: [{ ...publicKey.export({ format: 'jwk' }), use: 'sig', alg: 'RS256', kid: 'k1' }] });
      case '/connect/token': {
        server.tokenRequests.push(new URLSearchParams(route.request().postData() ?? ''));
        const n = server.tokenRequests.length;
        const accessToken = `access-${n}`;
        return json({ access_token: accessToken, token_type: 'Bearer', expires_in: 600, refresh_token: `refresh-${n}`, id_token: idToken(accessToken) });
      }
      case '/api/devices': {
        const all = new URL(route.request().url()).searchParams.get('includeRevoked') === 'true';
        return json(server.devices.filter((d) => d.userId === USERS[server.user].id && (all || d.status !== 'revoked')));
      }
      case '/api/devices/link-codes': {
        const deviceId: string | null = route.request().postDataJSON()?.deviceId ?? null;
        const code = `LINK-${linkCodes.size + 1}-${Date.now()}`;
        linkCodes.set(code, deviceId);
        return json({ code, expiresAt: new Date(Date.now() + 600_000).toISOString(), deviceId });
      }
      case '/api/backup/jobs':
        return json(server.jobs);
      case '/api/backup/jobs/j1': {
        const body = route.request().postDataJSON();
        server.savedJobs.push(body);
        server.jobs = [{ ...(server.jobs[0] as object), ...body }];
        return json(server.jobs[0]);
      }
      case '/api/backup/devices/d1/status':
        return json({ lastContactAt: null, jobs: [], agent: null, protocolRejectedAt: null, latestAgentVersion: null, updateAvailable: false });
      case '/api/backup/devices/d1/settings':
        return json({ uploadBandwidthLimitBytesPerSecond: null, version: 1 });
      case '/api/backup/devices/d1/pending-deletions':
        return json([]);
      case '/api/me':
        return json(USERS[server.user]);
      case '/api/auth/logout':
        return route.fulfill({ status: 204, headers });
      case '/api/spaces':
      case '/api/me/security-notices':
        return json([]);
      default: {
        if (/^\/api\/backup\/jobs\/[^/]+\/runs$/.test(new URL(route.request().url()).pathname)) return json({ items: server.runs, nextCursor: null });
        const forced = /^\/api\/devices\/([^/]+)\/force-relink$/.exec(new URL(route.request().url()).pathname);
        if (!forced) return json({});
        const device = server.devices.find((d) => d.id === forced[1]);
        if (device) device.status = 'relink_required';
        return route.fulfill({ status: 204, headers });
      }
    }
  };

  await page.route(`${APP}/**`, (route) => {
    const path = new URL(route.request().url()).pathname;
    const file = extname(path) ? join(DIST, path) : join(DIST, 'index.html');
    return existsSync(file)
      ? route.fulfill({
          body: readFileSync(file),
          contentType: TYPES[extname(file)] ?? 'application/octet-stream',
          headers: { 'Content-Security-Policy': shellCsp(bridge.config?.serverUrls ?? []) },
        })
      : route.fulfill({ status: 404 });
  });
  await page.route(`${SERVER}/**`, async (route) => {
    const request = route.request();
    if (server.offline) return route.abort('internetdisconnected');
    requests.push({ url: request.url(), headers: await request.allHeaders() });
    return answer(route);
  });
  await page.exposeFunction('recordBridgeCall', (method: string, options: unknown) => void calls.push({ method, options }));
  await page.exposeFunction('runPhone', (method: string, options: never) => {
    if (method === 'getDeviceStatus') return { value: { jobs: [], notices: [], battery: {}, notificationsAllowed: true, ...phone.status } };
    if (method === 'link') return { error: linkPhone(options), value: { deviceId: phone.status.deviceId } };
    if (method === 'unlink') return { error: unlinkPhone(options), value: {} };
    if (method === 'requestBatteryExemption') {
      if (phone.battery === 'accept') phone.status.battery = { optimizationExempt: true, powerSaveOrIdle: false };
      return { value: {} };
    }
    const picked =
      method === 'pickFolder' ? phone.pickers.folder : method === 'pickDocument' ? phone.pickers.document : undefined;
    if (picked) return 'code' in picked ? { error: picked } : { value: picked };
    if (method === 'requestMediaAccess') return { value: phone.pickers.media };
    if (method === 'getAllFilesAccess') return { value: phone.pickers.allFiles };
    if (method === 'openAllFilesAccessSettings' || method === 'refreshJobs') return { value: {} };
    return updatePhone(method);
  });
  /** The isolated screen: the callback URL it would capture, or null if the user closes it. */
  await page.exposeFunction('showSignInScreen', (authorizeUrl: string) => {
    if (server.screen === 'hang') return new Promise(() => undefined);
    if (server.screen === 'cancel') return null;
    const query = new URL(authorizeUrl).searchParams;
    nonce = query.get('nonce') ?? '';
    const state = server.screen === 'wrong_state' ? 'another-state' : (query.get('state') ?? '');
    const callback = new URLSearchParams({ code: `code-${++codes}`, state, iss: ISSUER });
    return `https://app.devicecloud.invalid/oauth/callback?${callback}`;
  });
  await page.addInitScript((fake: Bridge) => {
    const w = window as unknown as Record<string, any>;
    const listeners = new Map<string, { eventName: string; listener: (event: object) => void }>();
    const emit = (eventName: string, event: object) =>
      listeners.forEach((entry) => entry.eventName === eventName && entry.listener(event));
    let ids = 0;
    w['androidBridge'] = {};
    w['Capacitor'] = {
      PluginHeaders: [
        {
          name: 'DeviceCloudBackup',
          methods: [
            { name: 'getShellConfig', rtype: 'promise' },
            { name: 'configureServer', rtype: 'promise' },
            { name: 'openAuthorization', rtype: 'promise' },
            { name: 'getDeviceStatus', rtype: 'promise' },
            { name: 'link', rtype: 'promise' },
            { name: 'unlink', rtype: 'promise' },
            ...['runNow', 'stopRun', 'requestBatteryExemption', 'requestNotificationPermission', 'openNotificationSettings'].map((name) => ({
              name,
              rtype: 'promise',
            })),
            ...(fake.withoutUpdates ? [] : ['checkForUpdate', 'downloadUpdate', 'installUpdate']).map((name) => ({ name, rtype: 'promise' })),
            ...['refreshJobs', 'pickFolder', 'pickDocument', 'requestMediaAccess', 'getAllFilesAccess', 'openAllFilesAccessSettings'].map((name) => ({
              name,
              rtype: 'promise',
            })),
            { name: 'addListener', rtype: 'callback' },
            { name: 'removeListener', rtype: 'promise' },
          ],
        },
      ],
      nativeCallback: (_plugin: string, _method: string, options: { eventName: string }, listener: (event: object) => void) => {
        const id = String(++ids);
        listeners.set(id, { eventName: options.eventName, listener });
        return id;
      },
      nativePromise: async (_plugin: string, method: string, options: { url: string; callbackId: string }) => {
        await w['recordBridgeCall'](method, options);
        if (method === 'removeListener') return void listeners.delete(options.callbackId);
        if (method === 'openAuthorization') {
          const url: string | null = await w['showSignInScreen'](options.url);
          if (!url) throw Object.assign(new Error('cancelled_by_user'), { code: 'cancelled_by_user' });
          emit('authCallback', { url });
          return {};
        }
        if (method === 'runNow') {
          // The engine reports the Run it has just started.
          setTimeout(() => emit('runProgress', { jobId: (options as unknown as { jobId: string }).jobId, phase: 'uploading', files: 3, bytes: 1536 }), 100);
          return {};
        }
        if (method === 'getDeviceStatus' || method === 'link' || method === 'unlink' || method === 'requestBatteryExemption') {
          const result = await w['runPhone'](method, options);
          if (method !== 'getDeviceStatus') setTimeout(() => emit('statusChanged', {}));
          if (result.error) throw Object.assign(new Error(result.error.code), result.error);
          return result.value;
        }
        if (['refreshJobs', 'pickFolder', 'pickDocument', 'requestMediaAccess', 'getAllFilesAccess', 'openAllFilesAccessSettings'].includes(method)) {
          const result = await w['runPhone'](method, options);
          if (result.error) throw Object.assign(new Error(result.error.code), result.error);
          return result.value;
        }
        if (method === 'checkForUpdate' || method === 'downloadUpdate' || method === 'installUpdate') {
          const result = await w['runPhone'](method, options);
          if (result === 'hang') return new Promise(() => undefined);
          if (result.error) throw Object.assign(new Error(result.error.code), result.error);
          return result.value;
        }
        if (method !== 'getShellConfig') return {};
        if (fake.failure) throw Object.assign(new Error(fake.failure), { code: fake.failure });
        return fake.config;
      },
    };
  }, bridge);
  return { requests, calls, server, phone };
}
