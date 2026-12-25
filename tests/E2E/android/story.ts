import { expect, test } from '@playwright/test';
import { shell, until } from './adb';
import { App, deviceTime, expectNoAppFailures, keepEvidence } from './app';
import { seed, type PhoneFile } from './media';
import type { Trap } from './proxy';
import * as server from './server';
import { api } from '../support/nodes';
import { chooseFolder } from './ui';

/**
 * What every group starts with: a clean app with its own user on the shared stack, and the steps they repeat.
 * The tests of a group are steps of one story over the same installation, or, with {@link independent}, separate cases.
 */
export class Story {
  app!: App;
  user!: Awaited<ReturnType<typeof server.newUser>>;
  bearer = '';
  deviceId = '';
  phone!: { photos: PhoneFile[]; documents: PhoneFile[] };

  /** Configures the server, signs in and links the phone. */
  async link(): Promise<void> {
    await this.app.configureServer();
    await this.app.signIn(this.user.userName, this.user.password);
    await this.app.linkPhone();

    const devices = await server.devices(this.bearer);
    expect(devices.map((d) => d.status.toLowerCase())).toEqual(['active']);
    this.deviceId = devices[0].id;
    await server.deviceRoot(this.bearer, this.deviceId);
  }

  /** A Job that copies the folder seeded in Documents, chosen with the picker of the system. */
  async documentsJob(deletions: 'keep' | 'propagate'): Promise<string> {
    return this.job('Documentos', deletions, async () => {
      await this.app.page.getByTestId('job-form').getByRole('button', { name: 'Elegir carpeta…' }).click();
      await chooseFolder(['Documents', 'dc-e2e'], 'doc-01.txt');
    });
  }

  /** A Job of «Cámara y galería». */
  async galleryJob(deletions: 'keep' | 'propagate'): Promise<string> {
    return this.job('Galeria', deletions, () => this.app.page.getByTestId('job-form').getByRole('button', { name: 'Cámara y galería' }).click());
  }

  private async job(name: string, deletions: 'keep' | 'propagate', choose: () => Promise<void>): Promise<string> {
    const { name: spaceName } = await server.personalSpace(this.bearer);
    await this.app.createJob({ deviceId: this.deviceId, name, spaceName, source: name, deletions, choose });
    return (await server.jobs(this.bearer, this.deviceId)).find((job) => job.name === name)!.id;
  }

  /** Presses «Copiar ahora» and waits for the Run it causes to finish on the server. */
  async run(jobName: string, jobId: string): Promise<server.Run> {
    const runs = () => server.runs(this.bearer, jobId);
    // A Run of the schedule may be going on: it is not the one asked for.
    await until(`no Run of ${jobName} going on`, async () => (await runs()).every((run) => run.finishedAt), 120_000);
    const before = new Set((await runs()).map((run) => run.id));
    await this.app.copyNow(jobName);
    return until(`a finished Run of ${jobName}`, async () => (await runs()).find((r) => !before.has(r.id) && r.finishedAt), 180_000);
  }

  /** A Run that has to end without errors. */
  async copy(jobName: string, jobId: string): Promise<server.Run> {
    const run = await this.run(jobName, jobId);
    expect(run.state.toLowerCase()).toBe('completed');
    return run;
  }

  /** What «Ejecutar ahora» of the web does on the server; the phone learns of it when it asks for its Jobs. */
  async runNow(jobId: string): Promise<void> {
    expect((await api(this.bearer, 'POST', `/api/backup/jobs/${jobId}/run-now`)).status).toBe(202);
  }

  /** Asks for the Jobs until `probe` answers: the work of the previous Run may still be ending when first asked. */
  async asking<T>(what: string, probe: () => Promise<T | false | undefined>, timeoutMs = 120_000): Promise<T> {
    let asked = 0;
    return until(
      what,
      async () => {
        const found = await probe();
        if (!found && Date.now() - asked > 15_000) {
          // Throws while the web of a just opened app is not loaded yet: asked again on the next round.
          await this.app.askForJobs();
          asked = Date.now();
        }
        return found;
      },
      timeoutMs,
    );
  }

  /** Asks until a Run reaches the trap. */
  async reach(trap: Trap): Promise<void> {
    let caught = false;
    void trap.caught.then(() => (caught = true));
    await this.asking('the Run reaches the trap', async () => caught);
  }

  /** The files the server has of a source of this Device. */
  async onServer(source: string): Promise<server.ServerFile[]> {
    const root = await server.deviceRoot(this.bearer, this.deviceId);
    const folder = root.sources.get(source);
    return folder ? server.files(this.bearer, folder) : [];
  }
}

export const content = (files: { name: string; sha256: string }[]) =>
  files.map(({ name, sha256 }) => ({ name, sha256 })).sort((a, b) => a.name.localeCompare(b.name));

/**
 * The hooks of a group whose cases do not depend on each other: a failure does not leave the rest unrun. Each worker
 * prepares the installation in the `beforeEach` of its first case (a failed `beforeAll` would fail them all), and
 * Playwright starts another worker after a failure, so the next case begins clean.
 */
export function independent(photos: number, documents: number, prepare: (current: Story) => Promise<void>): Story {
  const current = new Story();
  let since = '';
  let ready = false;

  test.beforeAll(async () => {
    since = await deviceTime();
  });

  test.afterAll(async () => {
    await current.app?.close();
    if (since) await expectNoAppFailures(since);
  });

  test.beforeEach(async ({}, info) => {
    if (ready) {
      current.bearer = await current.user.bearer();
      return;
    }
    // Installing, linking and the first copy take longer than a case.
    info.setTimeout(info.timeout + 8 * 60_000);
    await start(current, photos, documents);
    current.bearer = await current.user.bearer();
    await prepare(current);
    ready = true;
  });

  keepEvidenceOfFailures();
  return current;
}

async function start(current: Story, photos: number, documents: number): Promise<void> {
  current.user = await server.newUser();
  current.phone = await seed(photos, documents);
  current.app = await App.startClean();
}

function keepEvidenceOfFailures(): void {
  test.afterEach(async ({}, info) => {
    if (info.status !== info.expectedStatus) await keepEvidence(info.title);
  });
}

/** The hooks of a group, with a phone that has `photos` photos and `documents` documents. */
export function story(photos: number, documents: number): Story {
  const current = new Story();
  test.describe.configure({ mode: 'serial' });
  let since = '';

  test.beforeAll(async () => {
    since = await deviceTime();
    await start(current, photos, documents);
  });

  test.afterAll(async () => {
    await current.app?.close();
    if (since) await expectNoAppFailures(since);
  });

  test.beforeEach(async () => {
    if (current.user) current.bearer = await current.user.bearer();
  });

  keepEvidenceOfFailures();
  return current;
}

/** No token of the session of the PWA in what the plugin and the app keep. */
export async function tokensKeptByTheApp(): Promise<string> {
  return shell('run-as app.devicecloud.android sh -c "grep -rl eyJ shared_prefs databases files no_backup 2>/dev/null || true"');
}
