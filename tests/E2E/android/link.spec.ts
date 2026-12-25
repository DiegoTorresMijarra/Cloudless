import { expect, test } from '@playwright/test';
import { revokeDevice } from '../support/devices';
import { shell, until } from './adb';
import { documentsFolder, write } from './media';
import { notified, tapNotification } from './notifications';
import * as server from './server';
import { content, story } from './story';

/**
 * Group «link» (issue 0254): the server stops accepting the credential of the phone. First because the owner asks for a
 * relink, which the phone does keeping its Device; then because the owner revokes it, which is for good.
 */
const phone = story(1, 5);
const ALERT = 'Vuelve a vincular este dispositivo';
const QUIET_MS = 20_000;
let jobId: string;
let rootId: string;

/** Takes the credential away with the app showing its Job, and asks for a copy: how the phone finds out. */
async function copyAfter(takeAway: () => Promise<void>): Promise<void> {
  const app = phone.app;
  await app.go('/this-device');
  const button = app.page.getByRole('button', { name: 'Copiar ahora' });
  await expect(button).toBeVisible();
  await takeAway();
  await button.click();
}

/** With the app in the background, the server is asked nothing for a while: what a phone retrying in a loop could not do. */
async function asksNothingMore(): Promise<void> {
  await shell('input keyevent KEYCODE_HOME');
  let seen = server.requestLog().length;
  let since = Date.now();
  await until(
    `${QUIET_MS / 1000} s without a request to the server`,
    async () => {
      const now = server.requestLog().length;
      if (now !== seen) [seen, since] = [now, Date.now()];
      return Date.now() - since >= QUIET_MS;
    },
    QUIET_MS * 3,
  );
}

const deviceStatuses = async () => (await server.devices(phone.bearer)).map((d) => [d.id, d.status.toLowerCase()]);

test('alerts and stops asking when the owner forces a relink', async () => {
  await phone.link();
  jobId = await phone.documentsJob('keep');
  await phone.copy('Documentos', jobId);
  rootId = (await server.deviceRoot(phone.bearer, phone.deviceId)).id;

  const answered = server.responseLog().length;
  await copyAfter(() => server.forceRelink(phone.bearer, phone.deviceId));

  await notified(ALERT);
  await asksNothingMore();
  // The phone tried to refresh once and was refused: what came before the relink was forced does not count.
  expect(server.responseLog().slice(answered).filter((answer) => answer === 'POST /connect/token 400')).toHaveLength(1);
  expect(await deviceStatuses()).toEqual([[phone.deviceId, 'relink_required']]);
});

test('relinks as the same Device, with its DeviceRoot and Jobs, and uploads only what is new', async () => {
  await write(documentsFolder, new Map([['doc-06.txt', Buffer.from('written while the phone had to be relinked\n')]]));
  const before = new Set((await server.runs(phone.bearer, jobId)).map((run) => run.id));

  await tapNotification(ALERT);
  await phone.app.relinkPhone();

  expect(await deviceStatuses()).toEqual([[phone.deviceId, 'active']]);
  expect((await server.deviceRoot(phone.bearer, phone.deviceId)).id).toBe(rootId);
  expect((await server.jobs(phone.bearer, phone.deviceId)).map((job) => job.id)).toEqual([jobId]);

  await phone.copy('Documentos', jobId);
  await expect.poll(async () => (await phone.onServer('Documentos')).map((f) => f.name), { timeout: 60_000 }).toHaveLength(6);
  const files = await phone.onServer('Documentos');
  expect(content(files).slice(0, 5)).toEqual(phone.phone.documents);
  expect(files.map((f) => f.versions)).toEqual([1, 1, 1, 1, 1, 1]);
  // A scheduled Run may have got there first: between all of them, one upload.
  const after = (await server.runs(phone.bearer, jobId)).filter((run) => !before.has(run.id));
  expect(after.reduce((total, run) => total + run.stats.uploaded, 0)).toBe(1);
});

test('alerts and stops asking when the owner revokes the Device', async () => {
  const kept = await phone.onServer('Documentos');

  await copyAfter(() => revokeDevice(phone.bearer, phone.deviceId));

  await notified(ALERT);
  await asksNothingMore();
  expect(await deviceStatuses()).toEqual([[phone.deviceId, 'revoked']]);
  expect(await phone.onServer('Documentos')).toEqual(kept);

  await tapNotification(ALERT);
  await expect(phone.app.page.getByText('Este móvil se revocó.')).toBeVisible();
});
