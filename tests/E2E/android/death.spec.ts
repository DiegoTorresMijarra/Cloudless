import { expect, test } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { api } from '../support/nodes';
import { adb, appId, shell, until } from './adb';
import { App } from './app';
import { documentsFolder, write, type PhoneFile } from './media';
import { startProxy, type PhoneRequest, type Proxy, type Trap } from './proxy';
import * as server from './server';
import { content, story } from './story';

/**
 * Group «death» (issue 0255): the process of the app is killed at each point of a Run and WorkManager brings it back. The
 * point is chosen by holding a request, or its answer, in a TLS proxy between the phone and the server, not by time. The
 * Runs are asked for as «Ejecutar ahora» does, so it is `devicecloud-run` that does them.
 */
const tlsPort = Number(process.env['ANDROID_E2E_TLS_PORT'] ?? 8443);
const RELAUNCH_LIMIT_MS = 60_000;
let proxy: Proxy;
let jobId: string;
let expected: PhoneFile[] = [];

// Before the hooks of the story: the phone reaches the server through the proxy from its first request.
test.beforeAll(async () => {
  proxy = await startProxy(tlsPort);
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${proxy.port}`);
});

const phone = story(1, 200);

test.afterAll(async () => {
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${tlsPort}`);
  await proxy?.close();
});

const runs = () => server.runs(phone.bearer, jobId);

/** Sends the app back and kills its process: with `am kill` if Android lets it, which only takes background processes. */
async function kill(): Promise<{ at: number; how: string }> {
  await shell('input keyevent KEYCODE_HOME');
  const how = await shell(
    `p=$(pidof ${appId}); [ -n "$p" ] || exit 1; am kill ${appId}; ` +
      `for i in 1 2 3 4 5 6 7 8 9 10; do [ "$(pidof ${appId})" != "$p" ] && { echo "am kill"; exit 0; }; sleep 0.1; done; ` +
      `run-as ${appId} kill -9 $p && echo "kill -9"`,
  );
  return { at: Date.now(), how };
}

/** What «Ejecutar ahora» of the web does: the request on the server and the app asking for its Jobs. */
async function runNow(): Promise<void> {
  const response = await api(phone.bearer, 'POST', `/api/backup/jobs/${jobId}/run-now`);
  expect(response.status).toBe(202);
}

const askForJobs = () =>
  phone.app.page.evaluate(() =>
    (window as unknown as { Capacitor: { nativePromise(p: string, m: string, o: object): Promise<unknown> } }).Capacitor.nativePromise('DeviceCloudBackup', 'refreshJobs', {}),
  );

/** Asks until the Run reaches the trap: the work of the previous Run may still be ending when first asked. */
async function reach(trap: Trap): Promise<void> {
  let caught = false;
  void trap.caught.then(() => (caught = true));
  let asked = 0;
  await until(
    'the Run reaches the point of the death',
    async () => {
      if (!caught && Date.now() - asked > 15_000) {
        // Throws while the web of a just opened app is not loaded yet: asked again on the next round.
        await askForJobs();
        asked = Date.now();
      }
      return caught;
    },
    120_000,
  );
}

async function newDocuments(phase: string, count: number): Promise<void> {
  const files = new Map(Array.from({ length: count }, (_, i) => [`${phase}-${i + 1}.txt`, Buffer.from(`${phase} ${randomBytes(24).toString('hex')}\n`)]));
  expected.push(...(await write(documentsFolder, files)));
}

interface Death {
  phase: string;
  at: number;
  /** The requests of the engine from the start of the case. */
  requests(): PhoneRequest[];
  /** The Runs there were before this case. */
  before: Set<string>;
}

/** Kills at the point of the trap and records what there was. */
async function die(phase: string, from: number, before: Set<string>): Promise<Death> {
  const { at, how } = await kill();
  console.log(`[death] ${phase}: ${how}`);
  return { phase, at, before, requests: () => proxy.requests.slice(from).filter((r) => r.engine) };
}

/** The dead Run goes on by itself, without opening the app, and the server ends up right. */
async function resumes(death: Death, waitMs = 150_000): Promise<void> {
  const after = () => death.requests().filter((r) => r.at > death.at);
  const run = await until(
    `the Run killed while ${death.phase} is completed`,
    async () => (await runs()).find((r) => !death.before.has(r.id) && r.finishedAt),
    waitMs,
  );
  const first = after()[0];
  if (first) console.log(`[death] ${death.phase}: ${first.at - death.at} ms to the first request of the relaunched process`);
  expect(run.state.toLowerCase()).toBe('completed');
  expect((await runs()).filter((r) => !death.before.has(r.id)).map((r) => r.id)).toEqual([run.id]);
  const kept = await phone.onServer('Documentos');
  expect(content(kept)).toEqual(content(expected));
  expect(kept.filter((file) => file.versions !== 1)).toEqual([]);
  expect(await server.trashedNames(phone.bearer)).toEqual([]);
  // For the next case the app is opened again: the dead one took its WebView with it.
  await phone.app.close();
  phone.app = await App.attach();
}

const openRuns = async (before: Set<string>) => (await runs()).filter((r) => !before.has(r.id)).map((r) => !!r.finishedAt);
const lines = (death: Death) => death.requests().filter((r) => r.at <= death.at).map((r) => r.line);
const known = async () => new Set((await runs()).map((run) => run.id));

test('dies while scanning 200 files', async () => {
  // This Run copies everything; the others only what each one adds.
  test.setTimeout(12 * 60_000);
  await phone.link();
  // Not exempt from battery optimisation: its work is not promoted to a foreground service when the app is in the back.
  await shell(`dumpsys deviceidle whitelist -${appId}`);
  // Hashing it keeps the scan busy long after the Run is opened.
  const big = await write(documentsFolder, new Map([['big.bin', randomBytes(64 * 1024 * 1024)]]));
  expected = [...phone.phone.documents, ...big];

  const from = proxy.requests.length;
  // Before the Job exists: the first Run may be the one of its schedule.
  const trap = proxy.trap('request', (line) => line === 'POST /api/backup/runs');
  jobId = await phone.documentsJob('keep');
  const before = new Set<string>();
  await runNow();
  await reach(trap);
  await shell('input keyevent KEYCODE_HOME');
  await trap.release();
  const death = await die('scanning', from, before);
  expect(lines(death).filter((line) => line.endsWith('/manifest'))).toEqual([]);
  await resumes(death, 6 * 60_000);
});

/** A case with `count` new files whose Run is killed with a request caught. */
function diesAt(phase: string, count: number, point: 'request' | 'answer', matches: () => (line: string) => boolean, check: (death: Death) => Promise<void>) {
  test(`dies ${phase}`, async () => {
    await newDocuments(phase.replace(/[^a-z0-9]+/gi, '-'), count);
    const before = await known();
    const from = proxy.requests.length;
    const trap = proxy.trap(point, matches());
    await runNow();
    await reach(trap);
    const death = await die(phase, from, before);
    await check(death);
    await resumes(death);
  });
}

const PATCH = /^PATCH \/(api\/)?uploads\//;
/** The `n`th chunk sent: every file of these cases goes in one. */
const patch = (n: number) => () => {
  let seen = 0;
  return (line: string) => PATCH.test(line) && ++seen === n;
};
const ending = (suffix: string) => () => (line: string) => line.startsWith('POST /api/backup/runs/') && line.endsWith(suffix);
const stillOpen = async (death: Death) => expect(await openRuns(death.before)).toEqual([false]);

diesAt('with a batch sent', 3, 'request', ending('/manifest'), stillOpen);

diesAt('closing the plan', 3, 'request', ending('/plan/close'), stillOpen);

test('dies while uploading and sends its first chunk again within a minute', async () => {
  await newDocuments('uploading', 3);
  const before = await known();
  const from = proxy.requests.length;
  const trap = proxy.trap('request', patch(2)());
  await runNow();
  await reach(trap);
  const death = await die('uploading', from, before);
  await stillOpen(death);
  const next = await until(
    'the first chunk of the relaunched slice',
    async () => death.requests().find((r) => r.at > death.at && PATCH.test(r.line)),
    150_000,
  );
  console.log(`[death] from the death to the first PATCH of the relaunched slice: ${next.at - death.at} ms`);
  expect(next.at - death.at).toBeLessThan(RELAUNCH_LIMIT_MS);
  await resumes(death);
});

diesAt('after the last chunk', 3, 'answer', patch(3), async (death) => {
  expect(lines(death).filter((line) => line.endsWith('/complete'))).toEqual([]);
  await stillOpen(death);
});

test('dies with complete not answered and does not open another Run', async () => {
  await newDocuments('completing', 3);
  const before = await known();
  const from = proxy.requests.length;
  const trap = proxy.trap('answer', ending('/complete')());
  await runNow();
  await reach(trap);
  const death = await die('completing', from, before);
  // The server has closed it already: what is left is the phone learning so.
  expect(await openRuns(death.before)).toEqual([true]);
  await until(
    'the relaunched process asks to complete again',
    async () => death.requests().find((r) => r.at > death.at && r.answeredAt && r.line.endsWith('/complete')),
    150_000,
  );
  await resumes(death);
});
