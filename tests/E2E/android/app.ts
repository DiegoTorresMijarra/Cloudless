import { _android, expect, type AndroidDevice, type Locator, type Page } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { adb, appId, serial, shell, until } from './adb';
import { appFailures, newAppFailures } from './crashes';
import { inFront, mainPid } from './retry';
import { confirmDialog, dump, dumpXml, fill, press } from './ui';

/** The app in the emulator: its web through the WebView, everything else with ui.ts. */
export const serverUrl = process.env.E2E_SERVER_URL ?? 'https://localhost:8443';

/** The line or lines of the activity in front, as `inFront` reads them. */
export const resumedActivities = () => shell('dumpsys activity activities | grep -E "topResumedActivity|mResumedActivity" || true');

/**
 * Opens the app, by its component (`am start -p` fails on the API 36 image), until it is the one in front. `-W` waits for
 * a window to be drawn: with another app covering ours right away it never is, so it is given a short while.
 */
export async function launch(): Promise<void> {
  await until(
    'the app in front',
    async () => {
      const started = await shell(
        `timeout 20 am start -W -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n ${appId}/.MainActivity 2>&1 || true`,
      );
      if (inFront(await resumedActivities(), await shell('am get-current-user'), appId)) return true;
      throw new Error(`am start answered:\n${started}`);
    },
    120_000,
  );
}

/**
 * `pm clear` answers before the kill that goes with it has happened: an app started right after it can be killed seconds
 * later. That kill is queued ahead of the broadcast that says the data is cleared, so idle broadcasts mean it is done.
 */
export async function clearApp(): Promise<void> {
  await shell(`pm clear ${appId}`);
  await shell('am wait-for-broadcast-idle');
}

/**
 * The new version is in place before the package manager is done with the old one: it still stops the package, and an
 * app started in between is removed with it, leaving a process without an activity.
 */
export async function settleInstall(): Promise<void> {
  await shell('pm wait-for-handler --timeout 60000');
  await shell('pm wait-for-background-handler --timeout 60000');
  await shell('am wait-for-broadcast-idle');
}

/** A page that does not answer is not on screen either. */
async function visible(page: Page): Promise<boolean> {
  let timer: NodeJS.Timeout | undefined;
  const silent = new Promise<string>((resolve) => (timer = setTimeout(() => resolve(''), 5_000)));
  const state = await Promise.race([page.evaluate(() => document.visibilityState as string).catch(() => ''), silent]);
  clearTimeout(timer);
  return state === 'visible';
}

export class App {
  private constructor(
    private readonly device: AndroidDevice,
    public page: Page,
  ) {}

  /** Cleared and started, with the permissions that are not part of what the specs test. */
  static async startClean(): Promise<App> {
    try {
      return await App.start();
    } catch (error) {
      await keepEvidence('start');
      throw error;
    }
  }

  private static async start(): Promise<App> {
    await clearApp();
    const sdk = Number(await shell('getprop ro.build.version.sdk'));
    const media = sdk >= 33 ? ['READ_MEDIA_IMAGES', 'READ_MEDIA_VIDEO', 'POST_NOTIFICATIONS'] : ['READ_EXTERNAL_STORAGE'];
    for (const permission of [...media, 'ACCESS_MEDIA_LOCATION']) await shell(`pm grant ${appId} android.permission.${permission}`);
    await shell(`dumpsys deviceidle whitelist +${appId}`);
    // The group `update` installs from the app; changing it while the app runs may kill it.
    await shell(`appops set ${appId} REQUEST_INSTALL_PACKAGES allow`);
    return App.attach();
  }

  /** Starts the app as it is and takes its WebView. */
  static async attach(): Promise<App> {
    await launch();
    return until('the page of the app on screen', () => App.onScreen(), 120_000);
  }

  /**
   * The page the user in front sees, or null yet. By the socket of its process: by package Playwright answers the first
   * WebView it knows, which may be of another user, of the sign-in process or one already gone.
   */
  private static async onScreen(): Promise<App | null> {
    const pid = mainPid(await shell('ps -A -o PID,USER,NAME'), await shell('am get-current-user'), appId);
    if (!pid) return null;
    // A connection per try: what one has seen of the WebViews does not leave it.
    const device = (await _android.devices({ omitDriverInstall: true })).find((d) => d.serial() === serial());
    if (!device) throw new Error(`Playwright does not see ${serial()}`);
    let found: App | null = null;
    try {
      const webView = await device.webView({ socketName: `webview_devtools_remote_${pid}` }, { timeout: 10_000 });
      for (const page of (await webView.page()).context().pages()) {
        if (!page.url().startsWith('https://localhost/') || !(await visible(page))) continue;
        page.setDefaultTimeout(60_000);
        found = new App(device, page);
        break;
      }
      return found;
    } finally {
      if (!found) await device.close();
    }
  }

  async close(): Promise<void> {
    await this.device.close();
  }

  /** Moves inside the PWA without loading it again, which would lose its session. */
  async go(path: string): Promise<void> {
    await this.page.evaluate((to) => {
      history.pushState({}, '', to);
      dispatchEvent(new PopStateEvent('popstate'));
    }, path);
  }

  async configureServer(): Promise<void> {
    await this.page.locator('#server-url').fill(serverUrl);
    await this.page.getByRole('button', { name: 'Conectar', exact: true }).click();
    await confirmDialog('localhost');
  }

  /** «Iniciar sesión» opens the isolated screen, which has the web sign-in of the server. */
  async signIn(userName: string, password: string): Promise<void> {
    await this.page.getByRole('button', { name: 'Iniciar sesión' }).click();
    const fields = async (index: number) =>
      until('the sign-in form', async () => (await dump()).filter((n) => n.className === 'android.widget.EditText')[index], 60_000);
    await fill(() => fields(0), userName);
    await fill(() => fields(1), password, { secret: true });
    // A slow server takes a while to leave the form: not sent again right away.
    await press('«Entrar»', (node) => node.text === 'Entrar' || node.description === 'Entrar', { everyMs: 15_000 });
    await this.page.waitForURL((url) => !url.pathname.startsWith('/login'), { timeout: 60_000 });
  }

  async linkPhone(): Promise<void> {
    await this.go('/this-device/link');
    await this.page.getByRole('button', { name: 'Vincular este móvil' }).click();
    await confirmDialog('¿Hacer copias para esta cuenta?');
    await expect(this.page.getByText('El móvil está vinculado.')).toBeVisible();
  }

  /** «Revincular», where the alert of the lost credential leads. */
  async relinkPhone(): Promise<void> {
    await this.page.waitForURL((url) => url.pathname === '/this-device/link');
    await this.page.getByRole('button', { name: 'Revincular' }).click();
    await confirmDialog('¿Hacer copias para esta cuenta?');
    await expect(this.page.getByText('El móvil está revinculado.')).toBeVisible();
  }

  /** A Job of this phone that copies to the personal Space, with one source chosen by `choose`. */
  async createJob(job: { deviceId: string; name: string; spaceName: string; source: string; deletions: 'keep' | 'propagate'; choose: () => Promise<void> }): Promise<void> {
    await this.go(`/devices/${job.deviceId}/jobs`);
    await this.page.getByRole('button', { name: 'Nuevo Job' }).click();
    const form = this.page.getByTestId('job-form');
    await form.getByLabel('Nombre del Job').fill(job.name);
    await form.getByRole('button', { name: 'Elegir carpeta de destino' }).click();
    await this.page.getByTestId('picker-folder').filter({ hasText: job.spaceName }).click();
    await this.page.getByTestId('picker-confirm').click();
    await job.choose();
    await expect(form.getByText('Origen elegido en este móvil:')).toBeVisible();
    await form.getByLabel('Nombre de la carpeta de origen').fill(job.source);
    await form.getByLabel('Solo con Wi-Fi').uncheck();
    await form.getByLabel('Solo mientras se carga').uncheck();
    await form.getByRole('radio', { name: job.deletions === 'keep' ? /^Conservar/ : /^Propagar/ }).check();
    await form.getByRole('button', { name: 'Guardar el Job' }).click();
    await expect(form).toBeHidden();
  }

  /** A call to the plugin, as the web of the app makes it. */
  private async bridge(method: string, options: object): Promise<void> {
    await this.page.evaluate(
      ([name, args]) => (window as unknown as { Capacitor: { nativePromise(p: string, m: string, o: object): Promise<unknown> } }).Capacitor.nativePromise('DeviceCloudBackup', name, args),
      [method, options] as const,
    );
  }

  /** The app asks the server for its Jobs, as «Este móvil» does. Needs no session of the web. */
  askForJobs(): Promise<void> {
    return this.bridge('refreshJobs', {});
  }

  /** The call behind «Copiar ahora», for when the button is disabled because a Run is going on. */
  askForCopy(jobId: string): Promise<void> {
    return this.bridge('runNow', { jobId });
  }

  /** «Copiar ahora» of a Job in «Este móvil». */
  async copyNow(name: string): Promise<void> {
    await (await this.copyNowButton(name)).click();
  }

  async copyNowButton(name: string): Promise<Locator> {
    await this.go('/this-device');
    const job = this.page.getByRole('listitem').filter({ has: this.page.getByRole('heading', { name, exact: true }) });
    return job.getByRole('button', { name: 'Copiar ahora' });
  }
}

/** Screenshot and window tree of the emulator, when a step fails. Never hides the failure with one of its own. */
/** Now on the clock of the device, as `logcat -T` takes it. */
export async function deviceTime(): Promise<string> {
  return `${await shell('date +%s')}.000`;
}

/**
 * Fails if the app had an ANR or an uncaught exception since `since`. With the error dialogs of the system hidden
 * (run.sh) nothing else would show it.
 */
export async function expectNoAppFailures(since: string): Promise<void> {
  const logcat = (await adb('logcat', '-d', '-v', 'brief', '-b', 'main,system,crash', '-T', since)).toString();
  expect(appFailures(logcat), 'ANR or FATAL EXCEPTION of the app in logcat').toEqual([]);
}

/**
 * The failures of the app written since this call, for a group that moves the clock of the phone: they are told apart by
 * line, over the whole log, not by time. `run.sh` empties the log before the tests and makes it large.
 */
export async function watchAppFailures(): Promise<() => Promise<string[]>> {
  const read = async () => appFailures((await adb('logcat', '-d', '-v', 'threadtime', '-b', 'main,system,crash')).toString());
  let seen = await read();
  return async () => {
    const now = await read();
    const fresh = newAppFailures(seen, now);
    seen = now;
    return fresh;
  };
}

/** The log of this moment: by the end of the run that of a failed case may be gone. Redacted as `run.sh` does with its own. */
async function keepLogcat(title: string): Promise<void> {
  const folder = join(__dirname, '..', '.android', 'artifacts');
  try {
    await mkdir(folder, { recursive: true });
    const log = await adb('logcat', '-d', '-v', 'threadtime', '-b', 'main,system,crash', '-t', '150000');
    const redacted = execFileSync('bash', ['-c', 'source "$1"; redact', 'bash', join(__dirname, 'redact.sh')], { input: log, maxBuffer: 64 * 1024 * 1024 });
    await writeFile(join(folder, `${title}.logcat.txt`), redacted);
  } catch (error) {
    console.warn(`no logcat of ${title}: ${String(error)}`);
  }
}

export async function keepEvidence(title: string): Promise<void> {
  const folder = join(__dirname, '..', '.android', 'artifacts');
  const name = title.replace(/[^A-Za-z0-9]+/g, '-').slice(0, 80);
  await mkdir(folder, { recursive: true });
  const keep = async (file: string, read: () => Promise<string | Buffer>) => {
    try {
      await writeFile(join(folder, file), await read());
    } catch (error) {
      console.warn(`no ${file}: ${String(error)}`);
    }
  };
  await keep(`${name}.png`, () => adb('exec-out', 'screencap', '-p'));
  await keep(`${name}.xml`, dumpXml);
  await keep(`${name}.windows.txt`, () => shell('dumpsys window windows'));
  await keepLogcat(name);
}
