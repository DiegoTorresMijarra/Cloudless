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
}

/** What the fake server and the fake sign-in screen do; the tests change it on the fly. */
export interface FakeServer {
  /** What happens on the isolated screen. */
  screen: 'approve' | 'cancel' | 'wrong_state' | 'hang';
  /** Who signs in on it. */
  user: keyof typeof USERS;
  offline: boolean;
  readonly tokenRequests: URLSearchParams[];
}

/**
 * Serves the bundle as the Capacitor WebView does, answers for the server (OpenID Connect included) and fakes the
 * native bridge, recording what goes to both. The app is served with the CSP of the shell; it does not exercise the
 * Kotlin plugin.
 */
export async function launch(page: Page, bridge: Bridge) {
  const requests: { url: string; headers: Record<string, string> }[] = [];
  const calls: { method: string; options: unknown }[] = [];
  const server: FakeServer = { screen: 'approve', user: 'ana', offline: false, tokenRequests: [] };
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
      case '/api/me':
        return json(USERS[server.user]);
      case '/api/auth/logout':
        return route.fulfill({ status: 204, headers });
      case '/api/spaces':
      case '/api/me/security-notices':
        return json([]);
      default:
        return json({});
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
    const listeners = new Map<string, (event: { url: string }) => void>();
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
            { name: 'addListener', rtype: 'callback' },
            { name: 'removeListener', rtype: 'promise' },
          ],
        },
      ],
      nativeCallback: (_plugin: string, _method: string, _options: unknown, listener: (event: { url: string }) => void) => {
        const id = String(++ids);
        listeners.set(id, listener);
        return id;
      },
      nativePromise: async (_plugin: string, method: string, options: { url: string; callbackId: string }) => {
        await w['recordBridgeCall'](method, options);
        if (method === 'removeListener') return void listeners.delete(options.callbackId);
        if (method === 'openAuthorization') {
          const url: string | null = await w['showSignInScreen'](options.url);
          if (!url) throw Object.assign(new Error('cancelled_by_user'), { code: 'cancelled_by_user' });
          listeners.forEach((listener) => listener({ url }));
          return {};
        }
        if (method !== 'getShellConfig') return {};
        if (fake.failure) throw Object.assign(new Error(fake.failure), { code: fake.failure });
        return fake.config;
      },
    };
  }, bridge);
  return { requests, calls, server };
}
