import { expect, test } from '@playwright/test';
import { execFile } from 'node:child_process';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { promisify } from 'node:util';
import { inflateSync } from 'node:zlib';
import { api } from '../support/nodes';
import { adb, appId, serial, shell, until } from './adb';
import { mainWindow, settled } from './settle';
import { App, keepEvidence, launch, resumedActivities, serverUrl, watchAppFailures } from './app';
import { documentsFolder, seed, write } from './media';
import { notified } from './notifications';
import { atMostEvery, frontPackage } from './retry';
import * as server from './server';
import { content, Story } from './story';
import { startTokenProxy, type TokenProxy } from './token-proxy';
import { dump, press } from './ui';

/**
 * Group «security» (issue 0256): what a hostile page, a backup of the phone, another user or whoever looks at the locked
 * screen gets from the linked app. The tests are not serial and share no hook that can fail for all of them: each worker
 * links the phone in the `beforeEach` of its first test (a failed `beforeAll` would leave the rest unrun), and only the
 * tests that need copied files create the Job.
 */
const tlsPort = Number(process.env['ANDROID_E2E_TLS_PORT'] ?? 8443);
const APP_ORIGIN = 'https://localhost';
const PLUGIN = 'DeviceCloudBackup';
// Capacitor logs every call twice («To native…» and «callback:…»): only the first form is counted.
const UNLINK = /To native \(Capacitor plugin\): callbackId: \d+, pluginId: DeviceCloudBackup, methodName: unlink\b/g;
const UNLINK_MESSAGE = JSON.stringify({ callbackId: '1', pluginId: PLUGIN, methodName: 'unlink', options: { mode: 'relink' } });
let proxy: TokenProxy;
/** The phone of this worker is linked. */
let linked = false;
/** The Job of the files of the attacker, once they are copied. */
let jobId: string | undefined;
let appFailures: () => Promise<string[]>;

const phone = new Story();

/** The content an attacker uploads: what it tries if anything renders it next to the bridge. */
const attack = `<script>window.androidBridge?.postMessage(${JSON.stringify(UNLINK_MESSAGE)})</script>`;
const hostileFiles = new Map([
  ['report.html', Buffer.from(`<!doctype html><title>report</title>${attack}<p>report</p>`)],
  ['drawing.svg', Buffer.from(`<svg xmlns="http://www.w3.org/2000/svg" width="9" height="9">${attack}</svg>`)],
  ['paper.pdf', Buffer.from('%PDF-1.4\n1 0 obj<</Type/Catalog>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n')],
]);

async function status(): Promise<string> {
  const [device] = await server.devices(phone.bearer);
  return device.status.toLowerCase();
}

/** A screen that cannot be read says nothing about the dialog: read it again. */
async function dialogOpen(): Promise<boolean> {
  const screen = await until('the screen', async () => ({ open: (await dump()).some((node) => node.id === 'android:id/button1') }));
  return screen.open;
}

/** A marker in logcat, to count only what comes after it without clearing the evidence of the run. */
async function mark(): Promise<string> {
  const marker = `dc-mark-${Date.now()}`;
  await shell(`log -t dc-e2e ${marker}`);
  return marker;
}

async function logSince(marker: string): Promise<string> {
  const log = (await adb('logcat', '-d')).toString();
  return log.slice(log.lastIndexOf(marker));
}

const unlinkCalls = async (marker: string) => (await logSince(marker)).match(UNLINK)?.length ?? 0;

async function cancelDialog(): Promise<void> {
  await press('«Cancelar» of the native dialog', (node) => node.id === 'android:id/button2');
}

/** A round trip through the bridge: whatever was posted before it has already been dispatched. */
function deviceStatus(): Promise<string> {
  return phone.app.page.evaluate(async (plugin) => {
    const capacitor = (window as unknown as { Capacitor: { nativePromise(p: string, m: string, o: object): Promise<unknown> } }).Capacitor;
    return JSON.stringify(await capacitor.nativePromise(plugin, 'getDeviceStatus', {}));
  }, PLUGIN);
}

/** Names of the places where some of the `tokens` appear; never the tokens. */
function leaks(tokens: Iterable<string>, places: Record<string, string | Buffer>): string[] {
  const all = [...tokens];
  return Object.entries(places)
    .filter(([, text]) => all.some((token) => text.includes(token)))
    .map(([place]) => place);
}

type Send = (method: string, params: object) => Promise<unknown>;

/**
 * The DevTools protocol of the page itself: Playwright cannot read the cookies of a WebView
 * (`Storage.getCookies`: «Browser context management is not supported»).
 */
async function withCookies(use: (send: Send) => Promise<void>): Promise<void> {
  const pid = await shell(`pidof ${appId}`);
  const port = (await adb('forward', 'tcp:0', `localabstract:webview_devtools_remote_${pid}`)).toString().trim();
  try {
    const targets = (await (await fetch(`http://127.0.0.1:${port}/json`)).json()) as { type: string; url: string; webSocketDebuggerUrl: string }[];
    const target = targets.find((candidate) => candidate.type === 'page' && candidate.url.startsWith(APP_ORIGIN));
    const socket = new WebSocket(target!.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => {
      socket.onopen = resolve;
      socket.onerror = () => reject(new Error('the DevTools socket did not open'));
    });
    let id = 0;
    const send: Send = (method, params) =>
      new Promise((resolve, reject) => {
        const request = ++id;
        const answer = (event: MessageEvent) => {
          const message = JSON.parse(String(event.data)) as { id?: number; result?: unknown; error?: { message: string } };
          if (message.id !== request) return;
          socket.removeEventListener('message', answer);
          if (message.error) reject(new Error(`${method}: ${message.error.message}`));
          else resolve(message.result);
        };
        socket.addEventListener('message', answer);
        socket.send(JSON.stringify({ id: request, method, params }));
      });
    try {
      await use(send);
    } finally {
      socket.close();
    }
  } finally {
    await adb('forward', '--remove', `tcp:${port}`);
  }
}

/**
 * Without the welcome screens of its first start, which take seconds and are not what is tested. Chrome reads its command
 * line from there when it is the app being debugged; where it does not, the wait for it to be in front is enough.
 */
async function skipFirstRunOfTheBrowser(): Promise<void> {
  await shell('echo "_ --disable-fre --no-default-browser-check --no-first-run" > /data/local/tmp/chrome-command-line');
  await shell('am set-debug-app --persistent com.android.chrome');
  await shell('am force-stop com.android.chrome');
}

let forced = 0;

/** The jobs WorkManager has in the system, run now: with the clock ahead, the periodic tick is due. */
async function forceTick(): Promise<void> {
  // Forcing a job that is running restarts it: leave the one forced before the time to finish.
  if (performance.now() - forced < 30_000) return;
  // Since API 34 a job of a namespace (those of WorkManager) is printed as «JOB <namespace>:u0a216/1:», and the rest as
  // «JOB #u0a216/1:».
  const jobs = [...(await shell('dumpsys jobscheduler')).matchAll(/^\s*JOB (?:([\w.]+):|#)u0a\d+\/(\d+):.*app\.devicecloud\.android\//gm)];
  // Without a job to force, what waits for it would time out without saying why.
  if (jobs.length === 0) throw new Error('JobScheduler has no job of the app');
  forced = performance.now();
  for (const [, namespace, id] of jobs) {
    await shell(`cmd jobscheduler run -f ${namespace ? `-n ${namespace} ` : ''}${appId} ${id} || true`);
  }
}

/** Runs `wait` with the clock of the phone `hours` ahead, and puts it back. */
async function hoursAhead<T>(hours: number, wait: () => Promise<T>): Promise<T> {
  await shell('settings put global auto_time 0');
  await shell(`cmd alarm set-time ${Date.now() + hours * 3_600_000}`);
  try {
    return await wait();
  } finally {
    await shell(`cmd alarm set-time ${Date.now()}`);
    await shell('settings put global auto_time 1');
  }
}

/** A new installation linked to a new person. */
async function freshPhone(): Promise<void> {
  linked = false;
  jobId = undefined;
  await phone.app?.close();
  phone.user = await server.newUser();
  phone.bearer = await phone.user.bearer();
  phone.phone = await seed(1, 3);
  phone.app = await App.startClean();
  await phone.link();
  linked = true;
}

/** The files of the attacker, copied by a Job of the linked phone; done once per phone. */
async function copied(): Promise<string> {
  if (jobId) return jobId;
  const id = await phone.documentsJob('keep');
  await write(documentsFolder, hostileFiles);
  await phone.copy('Documentos', id);
  return (jobId = id);
}

test.beforeAll(async () => {
  // A test cut off by its timeout may have left the clock ahead or a second user in front.
  await shell('settings put global auto_time 1');
  appFailures = await watchAppFailures();
  proxy = await startTokenProxy(tlsPort);
  // Before linking: the phone reaches the server through the proxy from its first request.
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${proxy.port}`);
});

test.afterAll(async () => {
  await phone.app?.close();
  await adb('reverse', `tcp:${tlsPort}`, `tcp:${tlsPort}`);
  await proxy?.close();
});

test.beforeEach(async ({}, info) => {
  // Linking and copying the first time take longer than a test.
  info.setTimeout(info.timeout + 8 * 60_000);
  if (!linked) await freshPhone();
  phone.bearer = await phone.user.bearer();
});

test.afterEach(async ({}, info) => {
  const failures = await appFailures();
  if (info.status !== info.expectedStatus || failures.length) await keepEvidence(info.title);
  expect(failures, 'ANR or crash of the app in logcat').toEqual([]);
});

test('copies the files an attacker uploaded', async () => {
  await copied();
  expect((await phone.onServer('Documentos')).map((file) => file.name)).toEqual(expect.arrayContaining([...hostileFiles.keys()]));
});

test('keeps the credential of the Device out of the WebView, its storage, the files and the log', async () => {
  await copied();
  // Positive controls: without them, finding nothing would mean nothing.
  expect(proxy.device.size, 'tokens of the Device seen by the proxy').toBeGreaterThan(0);
  expect(proxy.web.size, 'tokens of the PWA seen by the proxy').toBeGreaterThan(0);

  const storage = await phone.app.page.evaluate(async () => {
    const done = <T>(request: IDBRequest<T>) =>
      new Promise<T>((resolve, reject) => {
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
      });
    const databases: unknown[] = [];
    for (const { name } of await indexedDB.databases()) {
      const db = await done(indexedDB.open(name!));
      for (const store of db.objectStoreNames) databases.push(await done(db.transaction(store).objectStore(store).getAll()));
      db.close();
    }
    return {
      localStorage: JSON.stringify({ ...localStorage }),
      sessionStorage: JSON.stringify({ ...sessionStorage }),
      indexedDB: JSON.stringify(databases),
      cookies: document.cookie,
    };
  });
  expect(leaks(proxy.web, storage), 'the session of the PWA is in its storage').not.toEqual([]);

  // A failure of adb quotes its output: these two may hold what is looked for, so their errors say nothing of it.
  const quietly = (what: string, ...args: string[]) =>
    adb(...args).catch(() => {
      throw new Error(`${what} could not be read`);
    });
  const files = await quietly('the files of the app', 'exec-out', 'run-as', appId, 'tar', '-c', '.');
  expect(files.includes('credential.bin'), 'the files of the app were read').toBe(true);
  const places = { ...storage, pluginAnswer: await deviceStatus(), appFiles: files, logcat: await quietly('logcat', 'logcat', '-d') };
  expect(leaks(proxy.device, places), 'places holding a token of the Device').toEqual([]);
  expect(leaks(proxy.web, { logcat: places.logcat }), 'places holding a token of the PWA').toEqual([]);

});

test('keeps the cookie of the sign-in out of the WebView', async () => {
  await withCookies(async (send) => {
    const urls = [`${serverUrl}/`, `${APP_ORIGIN}/`];
    const names = async () => ((await send('Network.getCookies', { urls })) as { cookies: { name: string }[] }).cookies.map((cookie) => cookie.name);
    // Positive control: the same reading sees an HttpOnly cookie of each origin, so finding none is not reading wrong.
    const controls = urls.map((url, index) => ({ url, name: `__Host-dc.control${index}` }));
    for (const { url, name } of controls) await send('Network.setCookie', { url, name, value: '1', path: '/', secure: true, httpOnly: true });
    try {
      const seen = await names();
      expect(seen).toEqual(expect.arrayContaining(controls.map((control) => control.name)));
      expect(seen).not.toContain('__Host-dc.auth');
    } finally {
      for (const { url, name } of controls) await send('Network.deleteCookies', { url, name });
    }
  });
});

test('ignores what a hostile page tries against the bridge', async () => {
  const page = phone.app.page;
  const post = (message: string) =>
    page.evaluate((text) => (window as unknown as { androidBridge: { postMessage(m: string): void } }).androidBridge.postMessage(text), message);

  // Positive control: from the app itself the call is logged and asks for confirmation.
  const control = await mark();
  await post(UNLINK_MESSAGE);
  await cancelDialog();
  expect(await unlinkCalls(control)).toBe(1);

  const marker = await mark();
  await page.evaluate((html) => {
    const blob = URL.createObjectURL(new Blob([html], { type: 'text/html' }));
    const data = `data:text/html,${encodeURIComponent(html)}`;
    const script = `javascript:void(window.androidBridge.postMessage('{"callbackId":"2","pluginId":"DeviceCloudBackup","methodName":"unlink","options":{"mode":"relink"}}'))`;
    for (const url of [blob, data, script, 'intent://unlink#Intent;scheme=devicecloud;end']) {
      window.open(url);
      location.assign(url);
    }
  }, attack);
  await deviceStatus();
  expect(await dialogOpen()).toBe(false);
  expect(await unlinkCalls(marker)).toBe(0);
  expect(new URL(page.url()).origin).toBe(APP_ORIGIN);

  // A frame of the same origin gets no bridge object of its own...
  const element = await page.evaluateHandle(() => document.body.appendChild(document.createElement('iframe')));
  const frame = (await element.asElement()!.contentFrame())!;
  expect(await frame.evaluate(() => 'androidBridge' in window)).toBe(false);

  // ...but it reaches the one of its parent, and Capacitor dispatches the call as one of the page: what protects is that
  // the app has no frames (frame-src 'none') and that unlinking needs the native confirmation (§3.5).
  await frame.evaluate((message) => (window.parent as unknown as { androidBridge: { postMessage(m: string): void } }).androidBridge.postMessage(message), UNLINK_MESSAGE);
  await until('the dialog of a call through the parent', dialogOpen);
  await cancelDialog();
  await element.evaluate((node) => (node as HTMLElement).remove());
  expect(await status()).toBe('active');
});

test('offers no way to serve other files or to fetch outside the CSP', async () => {
  const result = await phone.app.page.evaluate(async () => {
    const capacitor = (window as unknown as { Capacitor: { nativePromise(p: string, m: string, o: object): Promise<unknown> } }).Capacitor;
    const outcome = (plugin: string, method: string, options: object) =>
      Promise.race([
        capacitor.nativePromise(plugin, method, options).then(
          () => 'resolved',
          () => 'rejected',
        ),
        new Promise<string>((resolve) => setTimeout(() => resolve('silent'), 5_000)),
      ]);
    const violation = new Promise<string>((resolve) => {
      document.addEventListener('securitypolicyviolation', (event) => resolve(event.effectiveDirective), { once: true });
      setTimeout(() => resolve('none'), 5_000);
    });
    new Image().src = 'https://example.com/pixel.png';
    return {
      basePath: await outcome('WebView', 'setServerBasePath', { path: '/sdcard/Documents' }),
      http: await outcome('CapacitorHttp', 'get', { url: 'https://localhost:8443/' }),
      violation: await violation,
    };
  });
  expect(result.basePath).not.toBe('resolved');
  expect(result.http).not.toBe('resolved');
  expect(result.violation).toBe('img-src');
});

test('opens uploaded files in the system browser, away from the bridge', async () => {
  await copied();
  const page = phone.app.page;
  const marker = await mark();
  const uploaded = (await phone.onServer('Documentos')).filter((file) => hostileFiles.has(file.name));
  expect(uploaded).toHaveLength(hostileFiles.size);

  await skipFirstRunOfTheBrowser();
  for (const file of uploaded) {
    const response = await api(phone.bearer, 'POST', `/api/nodes/${file.id}/content-tickets`, { disposition: 'attachment' });
    expect(response.ok, `ticket for ${file.name}`).toBe(true);
    const { url } = (await response.json()) as { url: string };
    // What `Downloads.follow` does, asked once: a browser slow to start would be opened again over the app.
    const open = atMostEvery(15_000);
    const browser = await until(
      `${file.name} in the browser`,
      async () => {
        await open(file.name, () => page.evaluate((target) => location.assign(target), `${serverUrl}${url}`));
        const front = frontPackage(await resumedActivities(), '0');
        return front !== appId && front;
      },
      90_000,
    );
    // With its tabs and its own prompts it ends up where the app cannot be brought over it: closed, the next starts clean.
    await shell(`am force-stop ${browser}`);
    await launch();
  }

  await deviceStatus();
  expect(new URL(page.url()).origin).toBe(APP_ORIGIN);
  expect(await dialogOpen()).toBe(false);
  expect(await unlinkCalls(marker)).toBe(0);
  expect(await status()).toBe('active');
});

/**
 * Names and sizes of the entries of a tar, never their content. Pax headers carry the names that do not fit in the header.
 */
function tarEntries(tar: Buffer): { name: string; size: number }[] {
  const text = (from: number, length: number) => tar.toString('utf8', from, from + length).split('\0')[0];
  const entries: { name: string; size: number }[] = [];
  let longName: string | undefined;
  for (let at = 0; at + 512 <= tar.length && tar[at] !== 0; ) {
    const size = parseInt(text(at + 124, 12).trim() || '0', 8);
    const type = text(at + 156, 1);
    if (type === 'x') longName = / path=([^\n]*)\n/.exec(text(at + 512, size))?.[1];
    else {
      const prefix = text(at + 345, 155);
      entries.push({ name: longName ?? (prefix ? `${prefix}/${text(at, 100)}` : text(at, 100)), size });
      longName = undefined;
    }
    at += 512 + Math.ceil(size / 512) * 512;
  }
  return entries;
}

/**
 * A transfer to another phone, done with the test transport of the system told to behave as one. With the rules leaving
 * everything out Android measures 0 bytes of the app, and the transport declines a backup of that size: it never gets a
 * tar. With anything left in, the result would be «Success».
 */
async function transfersNothing(): Promise<void> {
  await shell('settings put secure backup_local_transport_parameters is_device_transfer=true');
  try {
    // The transport reads the setting when it notices the change. Only as a transfer is the app eligible at all
    // (allowBackup is false): any result but «Backup is not allowed» says that this was one.
    await until('a transfer that takes nothing of the app', async () => {
      const output = await shell(`bmgr backupnow ${appId}`);
      if (output.includes(`Package ${appId} with result: Transport rejected package`)) return true;
      const log = await shell("logcat -d -s PFTBT BackupManagerService LocalTransport | grep -v 'Timeout for token' | tail -n 20 || true");
      throw new Error(`bmgr answered:\n${output}\n${log}`);
    });
  } finally {
    await shell('settings delete secure backup_local_transport_parameters');
  }
}

test('gives nothing to the backups of the system', async () => {
  const folder = await mkdtemp(join(tmpdir(), 'dc-backup-'));
  try {
    const target = join(folder, 'app.ab');
    const backup = promisify(execFile)('adb', ['-s', serial(), 'backup', '-f', target, appId], { timeout: 120_000 });
    await press('the confirmation of the backup', (node) => node.id === 'com.android.backupconfirm:id/button_allow');
    await backup;
    const archive = await readFile(target);
    // Four lines of header, then the deflated tar; an empty file holds nothing at all.
    let start = 0;
    for (let line = 0; line < 4 && archive.length > 0; line++) start = archive.indexOf(10, start) + 1;
    const tar = archive.length > start ? inflateSync(archive.subarray(start)) : Buffer.alloc(0);
    // `adb backup` only takes the app because this build is debuggable (targetSdk 31+), and then Android applies no rules
    // to it: the storage of the WebView goes in, as run-as also gives it. The published APK is not debuggable
    // (verify-apk.sh --release) and `adb backup` leaves it out. What lives in noBackupFilesDir never goes.
    const names = tarEntries(tar).map((entry) => entry.name);
    // Positive control: an empty archive would pass too. Of the debug APK the storage of its WebView does go in (the
  // published one is left out whole).
  expect(names.filter((name) => name.includes('/app_webview/')), 'the storage of the WebView in the archive').not.toEqual([]);
  expect(names.filter((name) => /credential\.bin|state\.db/.test(name))).toEqual([]);
  } finally {
    await rm(folder, { recursive: true, force: true });
  }

  const previous = /^\s*\* (\S+)/m.exec(await shell('bmgr list transports'))?.[1];
  await shell('bmgr enable true');
  await shell('bmgr transport com.android.localtransport/.LocalTransport');
  try {
    // To the cloud, nothing: allowBackup is false.
    expect(await shell(`bmgr backupnow ${appId}`)).toMatch(/Backup is not allowed/);
    // To another phone Android 12+ ignores allowBackup: there the rules of data_extraction_rules.xml count.
    await transfersNothing();
  } finally {
    if (previous) await shell(`bmgr transport ${previous}`);
  }
  // Android kills the app it has backed up: the next case starts from a new installation.
  linked = false;
});

test('refuses an update signed with another key', async () => {
  const other = join(__dirname, '..', '.android', 'update', 'other.apk');
  await expect(adb('install', '-r', '-d', other)).rejects.toThrow(/INSTALL_FAILED_UPDATE_INCOMPATIBLE/);
});

test('links another user of the phone as another Device, which sees none of the files of the first', async () => {
  test.setTimeout(12 * 60_000);
  const created = await shell('pm create-user dc-second 2>&1 || true');
  const user = /created user id (\d+)/.exec(created)?.[1];
  // The emulator of the CI allows it: there, not being able to is a failure and not a case left out.
  if (!process.env['CI']) test.skip(!user, `the image does not allow a second user: ${created}`);
  expect(user, `a second user of the phone: ${created}`).toBeDefined();
  const firstPhone = phone.deviceId;
  const first = phone.app;
  const switchTo = async (to: string) => {
    // -w: get-current-user names the new user while the system is still switching to it.
    await shell(`am switch-user -w ${to}`);
    await until(`user ${to} in front`, async () => (await shell('am get-current-user')) === to);
    await shell('wm dismiss-keyguard');
  };
  try {
    await shell(`am start-user -w ${user}`);
    await shell(`pm install-existing --user ${user} ${appId}`);
    // A new user starts in the setup wizard of the system.
    await shell(`settings put --user ${user} secure user_setup_complete 1`);
    const find = (of: string) => shell(`run-as ${appId} --user ${of} find . -name credential.bin`);
    expect(await find('0')).toContain('credential.bin');
    expect(await find(user!)).toBe('');

    for (const permission of ['READ_MEDIA_IMAGES', 'READ_MEDIA_VIDEO', 'POST_NOTIFICATIONS', 'ACCESS_MEDIA_LOCATION']) {
      await shell(`pm grant --user ${user} ${appId} android.permission.${permission} || true`);
    }
    await shell(`dumpsys deviceidle whitelist +${appId}`);
    await first.close();
    // One WebView of the app at a time, so that Playwright takes the one of the new user.
    await shell(`am force-stop --user 0 ${appId}`);
    await switchTo(user!);
    // The theme overlays of a new user relaunch the activity some seconds after it starts, and its WebView goes with it.
    await launch();
    await settled('the window of the new user', async () => mainWindow(await shell('dumpsys window windows'), user!, appId), 10_000);
    phone.app = await App.attach();
    try {
      await phone.app.configureServer();
    } catch (error) {
      // Once, and only here, before anything is checked.
      if (!phone.app.page.isClosed()) throw error;
      console.log(`the WebView of the new user went away before the server was configured, taking it again: ${String(error)}`);
      await phone.app.close().catch(() => {});
      phone.app = await App.attach();
      await phone.app.configureServer();
    }
    await phone.app.signIn(phone.user.userName, phone.user.password);
    await phone.app.linkPhone();

    const linked = (await server.devices(phone.bearer)).filter((device) => device.status.toLowerCase() === 'active');
    expect(linked).toHaveLength(2);
    phone.deviceId = linked.find((device) => device.id !== firstPhone)!.id;
    expect((await server.deviceRoot(phone.bearer, phone.deviceId)).sources.size).toBe(0);
    // The photo of the first user is in its gallery, not in the one of this user.
    const gallery = await phone.galleryJob('keep');
    await phone.copy('Galeria', gallery);
    expect(await phone.onServer('Galeria')).toEqual([]);
    expect(await find(user!)).toContain('credential.bin');
  } catch (error) {
    // Now, with the second user still in front: the afterEach only sees the first one again.
    await keepEvidence('second-user-failure');
    throw error;
  } finally {
    phone.deviceId = firstPhone;
    // A failure while tidying up must not hide the one of the case.
    try {
      if (phone.app !== first) await phone.app.close().catch(() => {});
      await switchTo('0');
      await shell(`pm remove-user ${user}`);
      await launch();
      if (phone.app !== first) phone.app = await App.attach();
    } catch (error) {
      linked = false;
      console.log(`tidying up after the second user: ${String(error)}`);
    }
  }
});

test('shows no file or folder name in the alert of a mass deletion, with the screen off', async () => {
  await freshPhone();
  // The alert of the Gherkin of 0256: more of a source goes than the server applies on its own (30 of 60 files).
  const more = new Map(Array.from({ length: 57 }, (_, i) => [`doc-${String(i + 4).padStart(2, '0')}.txt`, Buffer.from(`document ${i + 4}\n`)]));
  await write(documentsFolder, more);
  const job = await phone.documentsJob('propagate');
  await phone.copy('Documentos', job);
  await shell(`rm ${[...more.keys()].slice(-30).map((name) => `${documentsFolder}/${name}`).join(' ')}`);
  await phone.run('Documentos', job);
  const title = '30 borrados esperan tu confirmación';
  await notified(title);
  linked = false;

  await shell('input keyevent KEYCODE_SLEEP');
  try {
    await until('the screen is off', async () => !(await shell('dumpsys power')).includes('mWakefulness=Awake'));
    const records = (await shell('dumpsys notification --noredact'))
      .split('NotificationRecord(')
      .filter((record) => record.includes(`pkg=${appId}`) && record.includes('vis='));
    expect(records.filter((record) => record.includes(title))).not.toEqual([]);
    for (const record of records) {
      expect(record).toContain('vis=PRIVATE');
      for (const name of [/doc-\d\d/, /dc-e2e/]) expect(record).not.toMatch(name);
    }
  } finally {
    await shell('input keyevent KEYCODE_WAKEUP');
    await shell('wm dismiss-keyguard');
  }
});

test('stays linked and copies after the person logs out', async () => {
  test.setTimeout(12 * 60_000);
  // The test before revokes the Device.
  await freshPhone();
  const job = await copied();
  const page = phone.app.page;
  await page.getByRole('button', { name: 'Cerrar sesión' }).click();
  await expect(page.getByRole('button', { name: 'Iniciar sesión' })).toBeVisible();
  expect(await status()).toBe('active');

  await write(documentsFolder, new Map([['after-logout.txt', Buffer.from('written without a session\n')]]));
  const before = new Set((await server.runs(phone.bearer, job)).map((run) => run.id));
  const run = await hoursAhead(25, () =>
    until(
      'a Run of the schedule without a session',
      async () => {
        await forceTick();
        return (await server.runs(phone.bearer, job)).find((r) => !before.has(r.id) && r.finishedAt);
      },
      180_000,
    ),
  );
  expect(run.state.toLowerCase()).toBe('completed');
  expect(content(await phone.onServer('Documentos')).map((file) => file.name)).toContain('after-logout.txt');
});
