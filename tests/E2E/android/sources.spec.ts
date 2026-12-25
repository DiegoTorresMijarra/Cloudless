import { expect, test } from '@playwright/test';
import { appId, shell, until } from './adb';
import { insertCard, removeCard, type Card } from './card';
import { inMediaLibrary, photoContents, scan, write, type PhoneFile } from './media';
import * as server from './server';
import { content, story } from './story';

/**
 * Group «sources» (issue 0254): a source that stops being there is not a deletion. The card is ejected and the permission
 * of the folder is revoked, with both Jobs propagating: nothing goes to the trash of the server.
 */
const phone = story(5, 5);
let card: Card;
let cardPhotos: PhoneFile[];
const jobs: { documents?: string; gallery?: string } = {};

test.afterAll(async () => {
  if (card) await removeCard();
});

/** The photos the server has from the card. */
async function fromCard(): Promise<server.ServerFile[]> {
  const root = await server.deviceRoot(phone.bearer, phone.deviceId);
  const folder = (await server.folders(phone.bearer, root.sources.get('Galeria')!)).get(card.folder);
  return folder ? server.files(phone.bearer, folder) : [];
}

test('copies a folder, the gallery and the photos of the card', async () => {
  await phone.link();
  card = await insertCard();
  cardPhotos = await write(`${card.path}/DCIM/dc-e2e`, photoContents(3, 'card'));
  await scan(`${card.path}/DCIM/dc-e2e`);
  await inMediaLibrary(8);

  jobs.documents = await phone.documentsJob('propagate');
  jobs.gallery = await phone.galleryJob('propagate');
  await phone.copy('Documentos', jobs.documents);
  await phone.copy('Galeria', jobs.gallery);

  expect(content(await fromCard())).toEqual(cardPhotos);
  expect(content(await phone.onServer('Galeria'))).toEqual(content([...phone.phone.photos, ...cardPhotos]));
});

test('deletes nothing when the card is ejected', async () => {
  await card.eject();
  await inMediaLibrary(5);

  const run = await phone.run('Galeria', jobs.gallery!);

  expect([run.stats.deleted, run.stats.deletionPending]).toEqual([0, 0]);
  expect(content(await fromCard())).toEqual(cardPhotos);
  expect(await server.trashedNames(phone.bearer)).toEqual([]);
});

test('deletes nothing when the permission of the folder is revoked, and reports it', async () => {
  // Clearing the data of the provider of the folders takes back every grant it gave.
  await shell('pm clear com.android.externalstorage');
  await until('no grant of a folder left', async () =>
    !(await shell('dumpsys activity permissions')).split('\n').some((line) => line.includes('com.android.externalstorage.documents') && line.includes(appId)),
  );

  const run = await phone.run('Documentos', jobs.documents!);

  expect([run.stats.deleted, run.stats.deletionPending]).toEqual([0, 0]);
  expect((await server.runIssues(phone.bearer, run.id)).map((issue) => issue.code)).toContain('client_source_access_lost');
  expect(content(await phone.onServer('Documentos'))).toEqual(phone.phone.documents);
  expect(await server.trashedNames(phone.bearer)).toEqual([]);
});
