import { expect, test } from '@playwright/test';
import { appId, shell, until } from './adb';
import { App, keepEvidence, settleInstall } from './app';
import { publish } from './catalog';
import { documentsFolder, write } from './media';
import * as server from './server';
import { content, story } from './story';
import { confirmDialog, tap, waitNode } from './ui';

// Issue 0254, «actualización a un APK de prueba» (app-android.md §11): an APK of another key is refused before the
// installer; one of the same key is installed by the system, and the phone keeps its state and its credential.
const phone = story(0, 3);
let jobId = '';

const installedVersion = async () => /versionName=(\S+)/.exec(await shell(`dumpsys package ${appId}`))?.[1];
const back = () => server.devices(phone.bearer);
const button = (name: string) => phone.app.page.getByRole('button', { name, exact: true });

/** «Buscar actualizaciones» in «Este móvil», until the version published is offered. */
async function offered(version: string): Promise<void> {
  await button('Buscar actualizaciones').click();
  await expect(phone.app.page.getByText(`Hay una versión nueva: ${version} (`)).toBeVisible();
}

test('links the phone and copies the folder', async () => {
  await phone.link();
  jobId = await phone.documentsJob('keep');
  await phone.copy('Documentos', jobId);
  expect(await installedVersion()).toBe('0.1.0');
});

test('refuses an APK signed with another key before the installer', async () => {
  const fileName = await publish('other', '0.1.1', back);
  await phone.app.go('/this-device');
  await offered('0.1.1');
  await button('Descargar').click();

  await expect(phone.app.page.getByText('El APK descargado no está firmado con la misma clave que esta app: no se instala')).toBeVisible();
  await expect(button('Instalar')).toBeHidden();
  expect(server.requestLog()).toContain(`GET /api/agent-releases/packages/${fileName}`);
  expect(await shell(`run-as ${appId} sh -c "ls no_backup/updates 2>/dev/null || true"`)).toBe('');
  expect(await installedVersion()).toBe('0.1.0');
});

test('installs an APK signed with its key and keeps the state and the credential', async () => {
  await publish('next', '0.1.2', back);
  await offered('0.1.2');
  await button('Descargar').click();
  await expect(phone.app.page.getByText('La actualización está descargada y comprobada.')).toBeVisible();
  await button('Instalar').click();
  await confirmDialog('Instalar actualización');
  // The dialog of the installer of the system, in the English of the emulator.
  await tap(await waitNode('the installer to ask', (node) => node.id === 'android:id/button1' && /^(update|install)$/i.test(node.text), 60_000));
  await until('the new version installed', async () => (await installedVersion()) === '0.1.2', 120_000);

  // The update killed the app and its WebView with it.
  await settleInstall();
  await phone.app.close().catch(() => undefined);
  phone.app = await App.attach().catch(async (error) => {
    await keepEvidence('after-update');
    throw error;
  });
  await phone.app.go('/this-device');
  const installed = phone.app.page.getByText('Versión instalada: 0.1.2');
  const signIn = button('Iniciar sesión');
  await expect(installed.or(signIn)).toBeVisible();
  if (await signIn.isVisible()) {
    await phone.app.signIn(phone.user.userName, phone.user.password);
    await phone.app.go('/this-device');
  }
  await expect(installed).toBeVisible();

  const added = await write(documentsFolder, new Map([['doc-04.txt', Buffer.from('added after the update\n')]]));
  const run = await phone.copy('Documentos', jobId);

  expect(run.stats.uploaded).toBe(1);
  expect((await server.devices(phone.bearer)).map((d) => [d.id, d.status.toLowerCase()])).toEqual([[phone.deviceId, 'active']]);
  expect((await server.jobs(phone.bearer, phone.deviceId)).map((job) => job.id)).toEqual([jobId]);
  const files = await phone.onServer('Documentos');
  expect(content(files)).toEqual(content([...phone.phone.documents, ...added]));
  expect(files.map((f) => f.versions)).toEqual([1, 1, 1, 1]);
});
