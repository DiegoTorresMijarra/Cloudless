import { expect, test, type Page } from '@playwright/test';
import { existsSync, readFileSync } from 'node:fs';
import { extname, join, resolve } from 'node:path';
import { expectNoA11yViolations } from '../support/axe';

const DIST = resolve(__dirname, '../../../src/Web/devicecloud-pwa/dist-android/browser');
const APP = 'https://localhost';
const SERVER = 'https://nas.local:8443';
const TYPES: Record<string, string> = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml' };

test.skip(!existsSync(join(DIST, 'index.html')), 'No hay build "android" de la PWA (npx ng build --configuration android)');

interface Bridge {
  /** Answer of `getShellConfig`, or the `code` it fails with. */
  readonly config?: { configured: boolean; serverUrls: string[]; appVersion: string; versionCode: number };
  readonly failure?: string;
}

/** Serves the bundle as the Capacitor WebView does and records what goes to the server and to the bridge. */
async function launch(page: Page, bridge: Bridge) {
  const requests: { url: string; headers: Record<string, string> }[] = [];
  const calls: { method: string; options: unknown }[] = [];
  await page.route(`${APP}/**`, (route) => {
    const path = new URL(route.request().url()).pathname;
    const file = extname(path) ? join(DIST, path) : join(DIST, 'index.html');
    return existsSync(file)
      ? route.fulfill({ body: readFileSync(file), contentType: TYPES[extname(file)] ?? 'application/octet-stream' })
      : route.fulfill({ status: 404 });
  });
  await page.route(`${SERVER}/**`, async (route) => {
    const request = route.request();
    requests.push({ url: request.url(), headers: await request.allHeaders() });
    const headers = { 'Access-Control-Allow-Origin': APP, 'Access-Control-Allow-Headers': 'Authorization, Content-Type' };
    const body = request.url().endsWith('/api/setup/status') ? { completed: true } : {};
    await route.fulfill({ headers, json: body });
  });
  await page.exposeFunction('recordBridgeCall', (method: string, options: unknown) => void calls.push({ method, options }));
  await page.addInitScript((fake: Bridge) => {
    const w = window as unknown as Record<string, unknown>;
    w['androidBridge'] = {};
    w['Capacitor'] = {
      PluginHeaders: [
        { name: 'DeviceCloudBackup', methods: [{ name: 'getShellConfig', rtype: 'promise' }, { name: 'configureServer', rtype: 'promise' }] },
      ],
      nativePromise: (_plugin: string, method: string, options: unknown) => {
        (w['recordBridgeCall'] as (m: string, o: unknown) => void)(method, options);
        if (method !== 'getShellConfig') return Promise.resolve({});
        return fake.failure ? Promise.reject(Object.assign(new Error(fake.failure), { code: fake.failure })) : Promise.resolve(fake.config);
      },
    };
  }, bridge);
  return { requests, calls };
}

const config = (serverUrls: string[]) => ({ configured: serverUrls.length > 0, serverUrls, appVersion: '1.0.0', versionCode: 1 });

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`app Android, tema ${colorScheme} (issue 0244)`, () => {
    test.use({ colorScheme });

    test('sin servidor configurado solo se muestra la pantalla de conexión, y lo guarda con el puente', async ({ page }) => {
      const { calls, requests } = await launch(page, { config: config([]) });
      await page.goto(`${APP}/files`);
      await expect(page.getByRole('heading', { name: 'Conectar con tu servidor', exact: true })).toBeVisible();
      await expectNoA11yViolations(page, 'conexión con el servidor');
      expect(requests).toEqual([]);

      await page.getByRole('textbox', { name: 'Dirección principal', exact: true }).fill(SERVER);
      await page.getByRole('button', { name: 'Conectar', exact: true }).click();
      await expect.poll(() => calls.find((c) => c.method === 'configureServer')?.options).toEqual({ url: SERVER });
    });

    test('sin el puente del WebView se pide actualizarlo', async ({ page }) => {
      await launch(page, { failure: 'bridge_unsupported' });
      await page.goto(APP);
      await expect(page.getByText('Actualiza «Android System WebView»')).toBeVisible();
      await expectNoA11yViolations(page, 'WebView sin puente');
    });
  });
}

test('las llamadas van al servidor configurado y sin ngsw-bypass como cabecera', async ({ page }) => {
  const { requests } = await launch(page, { config: config([SERVER]) });
  await page.goto(`${APP}/login`);
  await expect.poll(() => requests.map((r) => new URL(r.url).pathname)).toContain('/api/setup/status');
  expect(requests.filter((r) => 'ngsw-bypass' in r.headers)).toEqual([]);
});
