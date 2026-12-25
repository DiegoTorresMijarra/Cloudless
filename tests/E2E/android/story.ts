import { expect, test } from '@playwright/test';
import { shell, until } from './adb';
import { App, deviceTime, expectNoAppFailures, keepEvidence } from './app';
import { seed, type PhoneFile } from './media';
import * as server from './server';
import { chooseFolder } from './ui';

/**
 * What every group starts with: a clean app with its own user on the shared stack, and the steps they repeat.
 * The tests of a group are steps of one story over the same installation.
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

  /** The files the server has of a source of this Device. */
  async onServer(source: string): Promise<server.ServerFile[]> {
    const root = await server.deviceRoot(this.bearer, this.deviceId);
    const folder = root.sources.get(source);
    return folder ? server.files(this.bearer, folder) : [];
  }
}

export const content = (files: { name: string; sha256: string }[]) =>
  files.map(({ name, sha256 }) => ({ name, sha256 })).sort((a, b) => a.name.localeCompare(b.name));

/** The hooks of a group, with a phone that has `photos` photos and `documents` documents. */
export function story(photos: number, documents: number): Story {
  const current = new Story();
  test.describe.configure({ mode: 'serial' });
  let since = '';

  test.beforeAll(async () => {
    since = await deviceTime();
    current.user = await server.newUser();
    current.phone = await seed(photos, documents);
    current.app = await App.startClean();
  });

  test.afterAll(async () => {
    await current.app?.close();
    if (since) await expectNoAppFailures(since);
  });

  test.beforeEach(async () => {
    if (current.user) current.bearer = await current.user.bearer();
  });

  test.afterEach(async ({}, info) => {
    if (info.status !== info.expectedStatus) await keepEvidence(info.title);
  });

  return current;
}

/** No token of the session of the PWA in what the plugin and the app keep. */
export async function tokensKeptByTheApp(): Promise<string> {
  return shell('run-as app.devicecloud.android sh -c "grep -rl eyJ shared_prefs databases files no_backup 2>/dev/null || true"');
}
