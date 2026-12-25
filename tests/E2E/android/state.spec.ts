import { expect, test } from '@playwright/test';
import { adb, appId, shell, until } from './adb';
import { App } from './app';
import { documentsFolder, write } from './media';
import { notified } from './notifications';
import { startProxy, type Proxy } from './proxy';
import { atMostEvery } from './retry';
import * as server from './server';
import { content, independent } from './story';

/**
 * Group «state» (issue 0255): what the phone keeps between Runs is damaged or cut. `state.db` overwritten with noise, and the
 * process dead between receiving a rotated refresh token and saving it (a point only the debug build has, armed with a file).
 */
const tlsPort = Number(process.env['ANDROID_E2E_TLS_PORT'] ?? 8443);
const ALERT = 'Vuelve a vincular este dispositivo';
const MARKER = 'die-before-saving-refresh';
/** Longer than the server takes a second use of a refresh token as a retry (DeviceRefreshReuseLeeway, 10 s). */
const PAST_THE_LEEWAY_MS = 15_000;
const QUIET_MS = 20_000;
let proxy: Proxy;
let jobId: string;

// Before the hooks of the story: the phone reaches the server through the proxy from its first request.
test.beforeAll(async () => {
  proxy = await startProxy(tlsPort);
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${proxy.port}`);
});

const phone = independent(1, 10, async (current) => {
  await current.link();
  jobId = await current.documentsJob('propagate');
  await current.copy('Documentos', jobId);
});

test.afterAll(async () => {
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${tlsPort}`);
  await proxy?.close();
});

async function reopen(): Promise<void> {
  await phone.app.close();
  phone.app = await App.attach();
}

/** A Run asked for as «Ejecutar ahora» does, until it ends: after a restart the web of the app has no session. */
async function runNow(): Promise<server.Run> {
  const runs = () => server.runs(phone.bearer, jobId);
  await until('no Run going on', async () => (await runs()).every((run) => run.finishedAt), 180_000);
  const before = new Set((await runs()).map((run) => run.id));
  await phone.runNow(jobId);
  return phone.asking('the Run asked for is finished', async () => (await runs()).find((run) => !before.has(run.id) && run.finishedAt), 180_000);
}

const names = async () => (await phone.onServer('Documentos')).map((file) => file.name).sort();

test('a corrupt state.db is rebuilt without a baseline and the next Run deletes nothing', async () => {
  test.setTimeout(10 * 60_000);
  const copied = await phone.onServer('Documentos');
  expect(content(copied)).toEqual(content(phone.phone.documents));
  const earlier = new Set((await server.runs(phone.bearer, jobId)).map((run) => run.id));

  await shell(`am force-stop ${appId}`);
  // Gone while there is no index to remember it: with a baseline it would be a deletion to propagate.
  await shell(`rm ${documentsFolder}/doc-01.txt`);
  await shell(`run-as ${appId} sh -c "cd no_backup/engine && rm -f state.db-wal state.db-shm && head -c 8192 /dev/urandom > state.db"`);
  await reopen();
  const run = await runNow();

  expect(run.state.toLowerCase()).toBe('completed');
  expect(await shell(`run-as ${appId} ls no_backup/engine`)).toContain('state.db.corrupt-');
  const since = (await server.runs(phone.bearer, jobId)).filter((r) => !earlier.has(r.id));
  expect(since.map((r) => [r.stats.deleted, r.stats.deletionPending, r.stats.uploaded])).toEqual(since.map(() => [0, 0, 0]));
  const kept = await phone.onServer('Documentos');
  expect(content(kept)).toEqual(content(copied));
  expect(kept.filter((file) => file.versions !== 1)).toEqual([]);
  expect(await server.trashedNames(phone.bearer)).toEqual([]);

  // That Run sets the baseline again: from here on a file gone from the phone is a deletion.
  await shell(`rm ${documentsFolder}/doc-02.txt`);
  expect((await runNow()).stats.deleted).toBe(1);
  expect(await server.trashedNames(phone.bearer)).toEqual(['doc-02.txt']);
  expect(await names()).toContain('doc-01.txt');
});

test('dying before the rotated refresh token is saved ends in «relink required», without a loop', async () => {
  test.setTimeout(10 * 60_000);
  await write(documentsFolder, new Map([['doc-11.txt', Buffer.from('never copied\n')]]));
  const kept = await names();
  const trashed = await server.trashedNames(phone.bearer);
  const tokenRequests = (from: number) => proxy.requests.slice(from).filter((r) => r.native && r.line === 'POST /connect/token');

  await shell(`am force-stop ${appId}`);
  await shell(`run-as ${appId} touch no_backup/${MARKER}`);
  const from = proxy.requests.length;
  // The refresh reaches the server; what the relaunched process asks next does not, or it would be a retry in time.
  proxy.cutAfter((r) => r.native && r.line === 'POST /connect/token');
  await phone.app.close();

  let asked = 0;
  await until(
    'the process dies with the rotated token unsaved',
    async () => {
      if (!(await shell(`run-as ${appId} ls no_backup`)).includes(MARKER)) return true;
      if (Date.now() - asked > 15_000) {
        asked = Date.now();
        phone.app = await App.attach();
        // Never answered if the process dies on it.
        void phone.app.askForJobs().catch(() => undefined);
      }
      return false;
    },
    180_000,
  );
  const answered = await until('the server has answered that refresh', async () => tokenRequests(from)[0]?.answeredAt);
  await shell(`am force-stop ${appId}`);
  await until('the leeway of the server is over', async () => Date.now() - answered > PAST_THE_LEEWAY_MS);

  const restored = proxy.requests.length;
  proxy.restore();
  await reopen();
  const ask = atMostEvery(15_000);
  await until('the app has asked with the old token', async () => {
    await ask('jobs', () => phone.app.askForJobs().catch(() => undefined));
    return tokenRequests(restored).length > 0;
  });
  await notified(ALERT);
  expect((await server.devices(phone.bearer)).map((d) => d.status.toLowerCase())).toEqual(['relink_required']);

  // No loop: it asks for nothing on its own, nor when it is opened again.
  await shell('input keyevent KEYCODE_HOME');
  let seen = proxy.requests.length;
  let since = Date.now();
  await until(
    `${QUIET_MS / 1000} s without a request of the phone`,
    async () => {
      if (proxy.requests.length !== seen) [seen, since] = [proxy.requests.length, Date.now()];
      return Date.now() - since >= QUIET_MS;
    },
    120_000,
  );
  await reopen();
  await phone.app.askForJobs().catch(() => undefined);
  expect(tokenRequests(restored)).toHaveLength(1);
  expect(await names()).toEqual(kept);
  expect(await server.trashedNames(phone.bearer)).toEqual(trashed);
});
