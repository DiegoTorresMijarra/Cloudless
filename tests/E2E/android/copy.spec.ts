import { expect, test } from '@playwright/test';
import { shell } from './adb';
import { documentsFolder, write } from './media';
import * as server from './server';
import { content, story, tokensKeptByTheApp } from './story';

/** Group «copy» (issue 0254): configure the server, sign in and link; first copy and incremental; a deletion propagated. */
const phone = story(50, 20);
const jobs: { documents?: string; gallery?: string } = {};

test('configures the server, signs in and links the phone', async () => {
  await phone.link();
  // The session of the PWA stays in its WebView.
  expect(await tokensKeptByTheApp()).toBe('');
});

test('makes the first copy of a folder and of the camera and gallery', async () => {
  jobs.documents = await phone.documentsJob('propagate');
  jobs.gallery = await phone.galleryJob('keep');

  await phone.copy('Documentos', jobs.documents);
  await phone.copy('Galeria', jobs.gallery);

  await expect.poll(async () => content(await phone.onServer('Documentos')), { timeout: 60_000 }).toEqual(phone.phone.documents);
  const gallery = await phone.onServer('Galeria');
  expect(content(gallery)).toEqual(phone.phone.photos);
  expect(gallery.length + (await phone.onServer('Documentos')).length).toBe(70);
  expect(await server.trashedNames(phone.bearer)).toEqual([]);
});

test('uploads nothing when nothing changed, and then only what changed', async () => {
  for (const [name, jobId] of [['Documentos', jobs.documents!], ['Galeria', jobs.gallery!]]) {
    const run = await phone.copy(name, jobId);
    expect([run.stats.uploaded, run.stats.linked, run.stats.deleted]).toEqual([0, 0, 0]);
  }
  expect((await phone.onServer('Documentos')).map((f) => f.versions)).toEqual(phone.phone.documents.map(() => 1));

  const changed = await write(documentsFolder, new Map([
    ['doc-01.txt', Buffer.from('changed on the phone, and longer than before\n'.repeat(3))],
    ['doc-21.txt', Buffer.from('added on the phone\n')],
  ]));
  phone.phone.documents = [changed[0], ...phone.phone.documents.slice(1), changed[1]];
  const run = await phone.copy('Documentos', jobs.documents!);

  expect(run.stats.uploaded).toBe(2);
  const files = await phone.onServer('Documentos');
  expect(content(files)).toEqual(phone.phone.documents);
  expect(files.map((f) => f.versions)).toEqual(phone.phone.documents.map((f) => (f.name === 'doc-01.txt' ? 2 : 1)));
});

test('sends to the trash of the server a file deleted from a folder that propagates', async () => {
  await shell(`rm ${documentsFolder}/doc-02.txt`);
  phone.phone.documents = phone.phone.documents.filter((f) => f.name !== 'doc-02.txt');

  const run = await phone.copy('Documentos', jobs.documents!);

  expect(run.stats.deleted).toBe(1);
  expect(content(await phone.onServer('Documentos'))).toEqual(phone.phone.documents);
  expect(await server.trashedNames(phone.bearer)).toEqual(['doc-02.txt']);
  expect(await phone.onServer('Galeria')).toHaveLength(50);
});
