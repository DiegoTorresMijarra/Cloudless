import { expect, test } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { adb, appId, shell, until } from './adb';
import { App, deviceTime } from './app';
import { documentsFolder, write, type PhoneFile } from './media';
import { startProxy, type Proxy } from './proxy';
import * as server from './server';
import { content, independent } from './story';

/**
 * Group «limits» (issue 0255): what Android takes away from a Run (another Run at once, the network, being awake, the app
 * itself with «force stop»). A Run is held with its first chunk in the proxy while the limit is set, and the server is
 * checked after each case. The end of the time of the `dataSync` service and the reboot are not here (app-android.md §16).
 */
const tlsPort = Number(process.env['ANDROID_E2E_TLS_PORT'] ?? 8443);
/** How long nothing may happen for it to count as not happening. */
const DOZE_MS = 45_000;
const QUIET_MS = 20_000;
/** A registered job of WorkManager, not a line of the history of the system. */
const SCHEDULED = new RegExp(`^\\s*JOB [^\\n]*${appId.replace(/\./g, '\\.')}/androidx\\.work\\.impl\\.background\\.systemjob\\.SystemJobService`, 'm');
const PATCH = /^PATCH \/(api\/)?uploads\//;
let proxy: Proxy;
let jobId: string;
let expected: PhoneFile[] = [];

// Before the hooks of the story: the phone reaches the server through the proxy from its first request.
test.beforeAll(async () => {
  proxy = await startProxy(tlsPort);
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${proxy.port}`);
});

const phone = independent(1, 3, async (current) => {
  await current.link();
  jobId = await current.documentsJob('keep');
  expected = [...current.phone.documents];
  await current.copy('Documentos', jobId);
});

const connected = async () => {
  await shell('svc wifi enable');
  await shell('svc data enable');
};
const awake = async () => {
  await shell('dumpsys deviceidle unforce');
  await shell('dumpsys battery reset');
};

test.afterAll(async () => {
  await connected();
  await awake();
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${tlsPort}`);
  await proxy?.close();
});

const runs = () => server.runs(phone.bearer, jobId);
const known = async () => new Set((await runs()).map((run) => run.id));
const since = async (before: Set<string>) => (await runs()).filter((run) => !before.has(run.id));
const scheduled = async () => SCHEDULED.test(await shell('dumpsys jobscheduler'));

async function newDocuments(prefix: string): Promise<void> {
  const files = new Map(Array.from({ length: 3 }, (_, i) => [`${prefix}-${i + 1}.txt`, Buffer.from(`${prefix} ${randomBytes(24).toString('hex')}\n`)]));
  expected.push(...(await write(documentsFolder, files)));
}

/** Holds the first chunk of a Run asked for with new files. */
async function held(prefix: string) {
  await newDocuments(prefix);
  const before = await known();
  const trap = proxy.trap('request', (line) => PATCH.test(line));
  await phone.runNow(jobId);
  await phone.reach(trap);
  return { before, trap };
}

/** True once nothing of the engine has arrived for a while. */
async function quiet(what: string): Promise<void> {
  const count = () => proxy.requests.filter((r) => r.engine).length;
  let seen = count();
  let from = Date.now();
  await until(
    what,
    async () => {
      if (count() !== seen) [seen, from] = [count(), Date.now()];
      return Date.now() - from >= QUIET_MS;
    },
    120_000,
  );
}

/** The server has every file once, nothing was deleted and every Run of the case is completed. */
async function consistent(before: Set<string>, count: number): Promise<server.Run[]> {
  const done = await until(
    `${count} finished Run`,
    async () => {
      const found = await since(before);
      return found.length >= count && found.every((run) => run.finishedAt) && found;
    },
    6 * 60_000,
  );
  expect(done.map((run) => run.state.toLowerCase())).toEqual(Array.from({ length: count }, () => 'completed'));
  const kept = await phone.onServer('Documentos');
  expect(content(kept)).toEqual(content(expected));
  expect(kept.filter((file) => file.versions !== 1)).toEqual([]);
  expect(await server.trashedNames(phone.bearer)).toEqual([]);
  return done;
}

test('«Copiar ahora» while another Run is going on waits for it instead of opening a second one', async () => {
  test.setTimeout(10 * 60_000);
  const { before, trap } = await held('twice');
  // The web does not offer it while a Run is going on; the plugin takes the call all the same.
  await expect(await phone.app.copyNowButton('Documentos')).toBeDisabled();
  await phone.app.askForCopy(jobId);
  const watched = Date.now() + 10_000;
  await until('no second Run while the first one is held', async () => {
    expect((await since(before)).map((run) => !!run.finishedAt)).toEqual([false]);
    return Date.now() > watched;
  });
  await trap.release();
  const [first, second] = (await consistent(before, 2)).sort((a, b) => a.startedAt.localeCompare(b.startedAt));
  expect(Date.parse(second.startedAt)).toBeGreaterThanOrEqual(Date.parse(first.finishedAt!));
});

test('a Run that loses the network is not cancelled and goes on when it is back', async () => {
  test.setTimeout(12 * 60_000);
  // Not exempt from battery optimisation, as a phone that never granted it.
  await shell(`dumpsys deviceidle whitelist -${appId}`);
  const { before, trap } = await held('offline');
  await shell('input keyevent KEYCODE_HOME');
  const from = await deviceTime();
  await shell('svc wifi disable');
  await shell('svc data disable');
  await until(
    'WorkManager says the work of the Run was stopped',
    async () => /RunWorker.*was cancelled/.test((await adb('logcat', '-d', '-b', 'main', '-T', from, '-s', 'WM-WorkerWrapper')).toString()),
    120_000,
  );
  // Not awaited: the stopped work may have dropped the request.
  void trap.release();
  await quiet('the stopped work asks for nothing');
  expect((await since(before)).map((run) => !!run.finishedAt)).toEqual([false]);
  await connected();
  await consistent(before, 1);
});

// Whether Android stops the work here depends on it being a foreground service or not (app-android.md §7.3), and the
// proxy is reached over adb, which Doze does not cut: what is checked is that the phone stays in Doze with the request
// let go without starting another Run, and the outcome. What Doze does to a real phone is for issue 0257.
test('a Run that goes through Doze ends once, with every file', async () => {
  test.setTimeout(12 * 60_000);
  const { before, trap } = await held('doze');
  await shell('input keyevent KEYCODE_HOME');
  await shell('dumpsys battery unplug');
  await shell('dumpsys deviceidle force-idle');
  expect(await shell('dumpsys deviceidle get deep')).toBe('IDLE');
  void trap.release();
  // With the request let go, the phone stays in Doze for a while: what had to wait for it to end would show now.
  const released = Date.now();
  await until(
    `${DOZE_MS / 1000} s more in Doze, with no second Run`,
    async () => {
      expect(await shell('dumpsys deviceidle get deep')).toBe('IDLE');
      expect(await since(before)).toHaveLength(1);
      return Date.now() - released >= DOZE_MS;
    },
    DOZE_MS * 3,
  );
  await awake();
  await consistent(before, 1);
});

test('after «force stop» nothing runs until the app is opened, which schedules it again', async () => {
  test.setTimeout(10 * 60_000);
  await newDocuments('stopped');
  expect(await scheduled()).toBe(true);
  const before = await known();
  await shell(`am force-stop ${appId}`);
  await phone.app.close();
  expect(await scheduled()).toBe(false);
  await phone.runNow(jobId);
  await quiet('the stopped app asks for nothing');
  expect(await since(before)).toEqual([]);

  phone.app = await App.attach();
  await until('the work is scheduled again', scheduled);
  await phone.asking('the Run asked for while it was stopped', async () => (await since(before)).find((run) => run.finishedAt), 180_000);
  await consistent(before, 1);
});
