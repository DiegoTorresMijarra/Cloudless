import { expect, test } from '@playwright/test';
import { shell, until } from './adb';
import { App, keepEvidence } from './app';
import { documentsFolder, seed, write, type PhoneFile } from './media';
import * as server from './server';
import { chooseFolder } from './ui';

/**
 * Group «copy» (issue 0254): configure the server, sign in and link; first copy and incremental; a deletion propagated.
 * The tests are steps of one story over the same installation.
 */
test.describe.configure({ mode: 'serial' });

let app: App;
let user: Awaited<ReturnType<typeof server.newUser>>;
let bearer: string;
let deviceId: string;
let phone: { photos: PhoneFile[]; documents: PhoneFile[] };
const jobs: { documents?: string; gallery?: string } = {};

test.beforeAll(async () => {
  user = await server.newUser();
  phone = await seed(50, 20);
  app = await App.startClean();
});

test.afterAll(async () => {
  await app?.close();
});

test.beforeEach(async () => {
  if (user) bearer = await user.bearer();
});

test.afterEach(async ({}, info) => {
  if (info.status !== info.expectedStatus) await keepEvidence(info.title);
});

/** Presses «Copiar ahora» and waits for the Run it causes to finish on the server. */
async function copy(jobName: string, jobId: string): Promise<server.Run> {
  // A Run of the schedule may be going on: it is not the one asked for.
  await until(`no Run of ${jobName} going on`, async () => (await server.runs(bearer, jobId)).every((run) => run.finishedAt), 120_000);
  const before = new Set((await server.runs(bearer, jobId)).map((run) => run.id));
  await app.copyNow(jobName);
  const run = await until(
    `a finished Run of ${jobName}`,
    async () => (await server.runs(bearer, jobId)).find((r) => !before.has(r.id) && r.finishedAt),
    180_000,
  );
  expect(run.state.toLowerCase()).toBe('completed');
  return run;
}

async function onServer(source: string): Promise<server.ServerFile[]> {
  const root = await server.deviceRoot(bearer, deviceId);
  const folder = root.sources.get(source);
  return folder ? server.files(bearer, folder) : [];
}

const content = (files: { name: string; sha256: string }[]) => files.map(({ name, sha256 }) => ({ name, sha256 }));

test('configures the server, signs in and links the phone', async () => {
  await app.configureServer();
  await app.signIn(user.userName, user.password);
  await app.linkPhone();

  const devices = await server.devices(bearer);
  expect(devices.map((d) => d.status.toLowerCase())).toEqual(['active']);
  deviceId = devices[0].id;
  await server.deviceRoot(bearer, deviceId);
  // The session of the PWA stays in its WebView: no token in what the plugin and the app keep.
  const kept = await shell('run-as app.devicecloud.android sh -c "grep -rl eyJ shared_prefs databases files no_backup 2>/dev/null || true"');
  expect(kept).toBe('');
});

test('makes the first copy of a folder and of the camera and gallery', async () => {
  const { name: spaceName } = await server.personalSpace(bearer);
  const form = () => app.page.getByTestId('job-form');
  await app.createJob({
    deviceId,
    name: 'Documentos',
    spaceName,
    source: 'Documentos',
    deletions: 'propagate',
    choose: async () => {
      await form().getByRole('button', { name: 'Elegir carpeta…' }).click();
      await chooseFolder(['Documents', 'dc-e2e'], 'doc-01.txt');
    },
  });
  await app.createJob({
    deviceId,
    name: 'Galeria',
    spaceName,
    source: 'Galeria',
    deletions: 'keep',
    choose: () => form().getByRole('button', { name: 'Cámara y galería' }).click(),
  });
  const created = await server.jobs(bearer, deviceId);
  jobs.documents = created.find((job) => job.name === 'Documentos')!.id;
  jobs.gallery = created.find((job) => job.name === 'Galeria')!.id;

  await copy('Documentos', jobs.documents);
  await copy('Galeria', jobs.gallery);

  await expect.poll(async () => content(await onServer('Documentos')), { timeout: 60_000 }).toEqual(phone.documents);
  const gallery = await onServer('Galeria');
  expect(content(gallery)).toEqual(phone.photos);
  expect(gallery.length + (await onServer('Documentos')).length).toBe(70);
  expect(await server.trashedNames(bearer)).toEqual([]);
});

test('uploads nothing when nothing changed, and then only what changed', async () => {
  for (const [name, jobId] of [['Documentos', jobs.documents!], ['Galeria', jobs.gallery!]]) {
    const run = await copy(name, jobId);
    expect([run.stats.uploaded, run.stats.linked, run.stats.deleted]).toEqual([0, 0, 0]);
  }
  expect((await onServer('Documentos')).map((f) => f.versions)).toEqual(phone.documents.map(() => 1));

  const changed = await write(documentsFolder, new Map([
    ['doc-01.txt', Buffer.from('changed on the phone, and longer than before\n'.repeat(3))],
    ['doc-21.txt', Buffer.from('added on the phone\n')],
  ]));
  phone.documents = [changed[0], ...phone.documents.slice(1), changed[1]];
  const run = await copy('Documentos', jobs.documents!);

  expect(run.stats.uploaded).toBe(2);
  const files = await onServer('Documentos');
  expect(content(files)).toEqual(phone.documents);
  expect(files.map((f) => f.versions)).toEqual(phone.documents.map((f) => (f.name === 'doc-01.txt' ? 2 : 1)));
});

test('sends to the trash of the server a file deleted from a folder that propagates', async () => {
  await shell(`rm ${documentsFolder}/doc-02.txt`);
  phone.documents = phone.documents.filter((f) => f.name !== 'doc-02.txt');

  const run = await copy('Documentos', jobs.documents!);

  expect(run.stats.deleted).toBe(1);
  expect(content(await onServer('Documentos'))).toEqual(phone.documents);
  expect(await server.trashedNames(bearer)).toEqual(['doc-02.txt']);
  expect(await onServer('Galeria')).toHaveLength(50);
});
