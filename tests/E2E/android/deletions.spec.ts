import { expect, test } from '@playwright/test';
import { shell } from './adb';
import { documentsFolder } from './media';
import { notified, tapNotification } from './notifications';
import * as server from './server';
import { content, story } from './story';

/**
 * Group «deletions» (issue 0254): half of a source of 60 files is deleted, more than the server applies on its own. The
 * phone alerts, the alert opens the web on the Job, and confirming there sends the files to the trash.
 */
const phone = story(1, 60);
let jobId: string;

const names = (files: { name: string }[]) => files.map((file) => file.name).sort();

test('keeps the files of a mass deletion, and alerts', async () => {
  await phone.link();
  jobId = await phone.documentsJob('propagate');
  await phone.copy('Documentos', jobId);
  expect(await phone.onServer('Documentos')).toHaveLength(60);

  const gone = phone.phone.documents.slice(30).map((file) => `${documentsFolder}/${file.name}`);
  await shell(`rm ${gone.join(' ')}`);
  const run = await phone.run('Documentos', jobId);

  expect([run.stats.deleted, run.stats.deletionPending]).toEqual([0, 30]);
  expect(content(await phone.onServer('Documentos'))).toEqual(phone.phone.documents);
  expect(await server.trashedNames(phone.bearer)).toEqual([]);
  await notified('30 borrados esperan tu confirmación');
});

test('opens the Job from the alert, and sends the files to the trash once confirmed', async () => {
  await tapNotification('30 borrados esperan tu confirmación');
  const page = phone.app.page;
  await page.waitForURL((url) => url.pathname === `/jobs/${jobId}`);

  const notice = page.getByTestId('pending-notice');
  await notice.getByRole('button', { name: 'Revisar los ficheros' }).click();
  await notice.getByRole('checkbox').check();
  await notice.getByRole('button', { name: 'Enviar a la papelera' }).click();
  await expect(page.getByTestId('pending-result')).toBeVisible();

  await expect.poll(async () => (await server.trashedNames(phone.bearer)).length, { timeout: 60_000 }).toBe(30);
  expect(await server.trashedNames(phone.bearer)).toEqual(names(phone.phone.documents.slice(30)));
  expect(content(await phone.onServer('Documentos'))).toEqual(phone.phone.documents.slice(0, 30));
});
