import { expect, test } from '@playwright/test';
import { adb, shell, until } from './adb';
import { documentsFolder, write } from './media';
import { notified, tapNotification } from './notifications';
import { startProxy, type Proxy } from './proxy';
import * as server from './server';
import { content, independent } from './story';

/**
 * Group «protocol» (issue 0254): the server asks for protocol 2 and the app, which speaks 1, stops syncing and asks to be
 * updated. The real server only has version 1: a TLS proxy between the phone and it answers the `426`.
 */
const tlsPort = Number(process.env['ANDROID_E2E_TLS_PORT'] ?? 8443);
const QUIET_MS = 20_000;
let proxy: Proxy;
let jobId: string;

// Before the hooks of the story: the phone reaches the server through the proxy from its first request.
test.beforeAll(async () => {
  proxy = await startProxy(tlsPort);
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${proxy.port}`);
});

const phone = independent(1, 3, async (current) => {
  await current.link();
  jobId = await current.documentsJob('keep');
  await current.copy('Documentos', jobId);
});

test.afterAll(async () => {
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${tlsPort}`);
  await proxy?.close();
});

const engineRequests = () => proxy.requests.filter((r) => r.engine && !r.line.includes('/api/agent-releases'));

test('links and copies through the proxy', async () => {
  expect(content(await phone.onServer('Documentos'))).toEqual(phone.phone.documents);
  // The proxy sees the engine: without this the silence checked next would mean nothing.
  expect(engineRequests().map((r) => r.line)).toContain('POST /api/backup/runs');
});

test('stops syncing on a 426 and asks to update the app', async () => {
  const runs = (await server.runs(phone.bearer, jobId)).map((run) => run.id);
  const kept = await phone.onServer('Documentos');
  await write(documentsFolder, new Map([['doc-04.txt', Buffer.from('written when the server already asked for protocol 2\n')]]));
  await phone.app.go('/this-device');
  const button = phone.app.page.getByRole('button', { name: 'Copiar ahora' });
  await expect(button).toBeVisible();

  proxy.require(2);
  await button.click();

  await notified('Actualiza la app');
  await shell('input keyevent KEYCODE_HOME');
  let seen = engineRequests().length;
  let since = Date.now();
  await until(
    `${QUIET_MS / 1000} s without a request of the engine`,
    async () => {
      const now = engineRequests().length;
      if (now !== seen) [seen, since] = [now, Date.now()];
      return Date.now() - since >= QUIET_MS;
    },
    QUIET_MS * 3,
  );
  // Requests already on their way may be refused together; a loop would be many more.
  const refused = proxy.requests.filter((r) => r.refused).length;
  expect(refused).toBeGreaterThanOrEqual(1);
  expect(refused).toBeLessThanOrEqual(3);
  expect((await server.runs(phone.bearer, jobId)).map((run) => run.id)).toEqual(runs);
  expect(await phone.onServer('Documentos')).toEqual(kept);
  expect((await server.devices(phone.bearer)).map((d) => d.status.toLowerCase())).toEqual(['active']);

  await tapNotification('Actualiza la app');
  await expect(phone.app.page.getByText('Esta versión de la app no es compatible con el servidor').first()).toBeVisible();
});
