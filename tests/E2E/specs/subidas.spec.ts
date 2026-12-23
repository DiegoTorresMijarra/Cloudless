import { createHash, randomBytes } from 'node:crypto';
import { rm, writeFile } from 'node:fs/promises';
import type { Page, Route } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { uniqueName } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api, childId, childIds, createFolder, setAce } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';

// Issue 0158: tus client and upload queue.
const MiB = 1024 * 1024;
const main = (page: Page) => page.getByRole('main');
const names = (page: Page) => main(page).getByTestId('node-name');
const queue = (page: Page) => page.getByRole('region', { name: 'Subidas', exact: true });
const uploadButton = (page: Page) => main(page).getByRole('button', { name: 'Subir ficheros', exact: true });
const file = (name: string, size: number) => ({ name, mimeType: 'application/octet-stream', buffer: randomBytes(size) });
type FileData = ReturnType<typeof file>;

async function userWithFolder() {
  const user = await createActiveUser('user', 'lucia');
  const token = await accessTokenFor(user.userName, userPassword);
  const root = await personalRootNodeId(user.userName);
  const docs = await createFolder(token, root, 'Docs');
  return { ...user, token, root, docs };
}

async function openDocs(page: Page, user: { userName: string; docs: string }): Promise<void> {
  await login(page, user.userName, userPassword);
  await page.goto(`/files/${user.docs}`);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Docs');
}

async function choose(page: Page, ...files: FileData[]): Promise<void> {
  const chooser = page.waitForEvent('filechooser');
  await uploadButton(page).click();
  await (await chooser).setFiles(files);
}

async function sha256Of(page: Page, token: string, nodeId: string): Promise<string> {
  const ticket = (await (await api(token, 'POST', `/api/nodes/${nodeId}/content-tickets`, { disposition: 'attachment' })).json()) as { url: string };
  const response = await page.request.get(ticket.url);
  expect(response.status()).toBe(200);
  return createHash('sha256').update(await response.body()).digest('hex');
}

/** Holds the `n`-th PATCH until it is released; the others go through. */
async function gatePatch(page: Page, n: number) {
  let count = 0;
  let arrived!: (route: Route) => void;
  const held = new Promise<Route>((resolve) => (arrived = resolve));
  const offsets: number[] = [];
  await page.route('**/uploads/**', async (route) => {
    if (route.request().method() !== 'PATCH') return route.fallback();
    offsets.push(Number(route.request().headers()['upload-offset']));
    if (++count === n) arrived(route);
    else await route.fallback();
  });
  return { held, offsets };
}

async function nothingStored(page: Page): Promise<void> {
  const stored = await page.evaluate(async () => ({
    local: Object.keys(localStorage).filter((k) => /tus|upload/i.test(k + localStorage.getItem(k))),
    databases: (await indexedDB.databases()).map((d) => d.name).filter((n) => /tus|upload/i.test(n ?? '')),
  }));
  expect(stored).toEqual({ local: [], databases: [] });
}

test('sube dos ficheros, aparecen en la carpeta y se anuncia el final @mobile', async ({ page }) => {
  const user = await userWithFolder();
  await openDocs(page, user);

  await choose(page, file('a.pdf', 3 * MiB), file('b.jpg', 12 * MiB));

  await expect(queue(page).getByRole('progressbar', { name: 'Progreso de a.pdf', exact: true })).toBeVisible();
  await expect(queue(page).getByRole('progressbar', { name: 'Progreso de b.jpg', exact: true })).toBeVisible();
  await expect(names(page)).toHaveText(['a.pdf', 'b.jpg']);
  await expect(page.locator('.cdk-live-announcer-element')).toHaveText('2 ficheros subidos');
  await expect(queue(page)).toContainText('2 de 2 ficheros');
});

test('un corte de red pausa la subida y se reanuda desde el offset confirmado', async ({ page }) => {
  const user = await userWithFolder();
  await openDocs(page, user);
  const big = file('grande.bin', 40 * MiB);
  const gate = await gatePatch(page, 3);
  await choose(page, big);
  const held = await gate.held;

  await page.context().setOffline(true);
  await held.abort('internetdisconnected');
  await expect(queue(page)).toContainText('Sin conexión');
  await expect(names(page)).toHaveCount(0);
  await page.context().setOffline(false);

  await expect(names(page)).toHaveText(['grande.bin']);
  // Two chunks were confirmed; the third goes again from there, never from zero.
  expect(gate.offsets.slice(0, 4)).toEqual([0, 8 * MiB, 16 * MiB, 16 * MiB]);
  const id = await childId(user.token, user.docs, 'grande.bin');
  expect(await sha256Of(page, user.token, id)).toBe(createHash('sha256').update(big.buffer).digest('hex'));
});

test.describe('registro de las subidas', () => {
  // Without the service worker the registration can be held and cut from the test.
  test.use({ serviceWorkers: 'block' });
  const registration = '**/api/uploads/interactive';

  test('un corte durante el registro deja la cola esperando y sigue sola al volver la red', async ({ page }) => {
    const user = await userWithFolder();
    await openDocs(page, user);
    let registrations = 0;
    await page.route(registration, async (route) => {
      if (++registrations > 1) return route.fallback();
      await page.context().setOffline(true);
      await route.abort('internetdisconnected');
    });

    await choose(page, file('a.pdf', MiB), file('b.jpg', MiB));

    await expect(queue(page).getByRole('listitem').filter({ hasText: 'Esperando a la conexión' })).toHaveCount(2);
    await expect(queue(page).getByRole('button', { name: /^Reintentar/ })).toHaveCount(0);
    await page.context().setOffline(false);

    await expect(names(page)).toHaveText(['a.pdf', 'b.jpg']);
    await expect(queue(page)).toContainText('2 de 2 ficheros');
    expect(registrations).toBe(2);
    expect((await childIds(user.token, user.docs)).size).toBe(2);
  });

  test('un fichero borrado antes de enviarse dice que no se ha podido leer', async ({ page }) => {
    const user = await userWithFolder();
    await openDocs(page, user);
    let arrived!: (route: Route) => void;
    const held = new Promise<Route>((resolve) => (arrived = resolve));
    await page.route(registration, (route) => arrived(route));
    const path = test.info().outputPath('borrado.bin');
    await writeFile(path, randomBytes(MiB));
    const chooser = page.waitForEvent('filechooser');
    await uploadButton(page).click();
    await (await chooser).setFiles(path);
    const route = await held;

    await rm(path);
    await route.fallback();

    await expect(queue(page)).toContainText('No se ha podido leer el fichero: se ha movido, borrado o cambiado');
    await expect(queue(page)).not.toContainText('No se pudo conectar');
  });
});

test('pausar, reanudar y cancelar con teclado; axe en los dos temas; cancelar no crea Versión', async ({ page }) => {
  const user = await userWithFolder();
  await openDocs(page, user);
  const gate = await gatePatch(page, 1);
  await choose(page, file('video.mp4', 10 * MiB));
  const held = await gate.held;

  const pause = queue(page).getByRole('button', { name: 'Pausar video.mp4', exact: true });
  await pause.focus();
  await page.keyboard.press('Enter');
  await expect(queue(page)).toContainText('En pausa');
  await held.abort();
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `cola de subidas (${colorScheme})`);
  }
  const resume = queue(page).getByRole('button', { name: 'Reanudar video.mp4', exact: true });
  await expect(resume).toBeVisible();
  await page.keyboard.press('Tab');
  await expect(queue(page).getByRole('button', { name: 'Cancelar video.mp4', exact: true })).toBeFocused();
  const cancelled = page.waitForResponse((r) => /\/api\/uploads\/[^/]+\/cancel$/.test(r.url()));
  await page.keyboard.press('Enter');

  expect((await cancelled).status()).toBe(204);
  // With no row left, the focus goes to the title and the panel stays until it is cleared (issue 0159).
  await expect(queue(page).getByRole('heading', { name: 'Subidas', exact: true })).toBeFocused();
  await expect(queue(page).getByRole('listitem')).toHaveCount(0);
  await queue(page).getByRole('button', { name: 'Quitar terminadas', exact: true }).click();
  await expect(queue(page)).toHaveCount(0);
  expect((await childIds(user.token, user.docs)).size).toBe(0);
});

test('una cola larga dibuja solo las filas visibles y el foco pasa a la fila siguiente @mobile', async ({ page }) => {
  const user = await userWithFolder();
  await openDocs(page, user);
  // No transfer ever advances: the queue stays as it is.
  await page.route('**/uploads/**', (route) => (route.request().method() === 'PATCH' ? undefined : route.fallback()));

  await choose(page, ...Array.from({ length: 40 }, (_, i) => file(`f${i}.bin`, 10)));

  await expect(queue(page)).toContainText('0 de 40 ficheros');
  await expect(queue(page).getByRole('button', { name: 'Cancelar f0.bin', exact: true })).toBeVisible();
  expect(await queue(page).getByRole('listitem').count()).toBeLessThan(15);
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `cola larga (${colorScheme})`);
  }
  // Each cancellation removes the first row; the focus is already on the next one.
  await queue(page).getByRole('button', { name: 'Cancelar f0.bin', exact: true }).focus();
  for (let i = 1; i <= 6; i++) {
    await page.keyboard.press('Enter');
    // Only once the list is drawn without the row: the focus has to be there after that, not just before.
    await expect(queue(page)).toContainText(`${i} cancelados`);
    await expect(queue(page).getByRole('button', { name: `Cancelar f${i}.bin`, exact: true })).toBeFocused();
  }
});

test('sin cuota no se transfiere nada', async ({ page }) => {
  const user = await userWithFolder();
  const root = await accessTokenFor(superadmin.userName, superadmin.password);
  const created = await api(root, 'POST', '/api/spaces', { name: uniqueName('Cuota'), ownerUserId: user.id, quotaBytes: 7 * MiB });
  const space = (await created.json()) as { rootNodeId: string };
  const docs = await createFolder(user.token, space.rootNodeId, 'Docs');
  const sent: string[] = [];
  page.on('request', (r) => void (new URL(r.url()).pathname.startsWith('/uploads') && sent.push(r.method())));
  await openDocs(page, { userName: user.userName, docs });

  await choose(page, file('foto.jpg', 12 * MiB));

  await expect(queue(page)).toContainText('No hay espacio: faltan 5 MB en el Espacio');
  expect(sent).toEqual([]);
});

test('un nombre ocupado antes de terminar queda en conflicto', async ({ page }) => {
  const user = await userWithFolder();
  await openDocs(page, user);
  const gate = await gatePatch(page, 1);
  await choose(page, file('nuevo.txt', 100));
  const held = await gate.held;

  await createFolder(user.token, user.docs, 'nuevo.txt');
  await held.fallback();

  await expect(queue(page)).toContainText('En conflicto');
  await expect(queue(page).getByRole('button', { name: 'Reintentar nuevo.txt', exact: true })).toBeVisible();
  // Issue 0159: "Reintentar" asks what to do with the name instead of colliding again.
  await queue(page).getByRole('button', { name: 'Reintentar nuevo.txt', exact: true }).click();
  await expect(page.getByRole('dialog').locator('label:has(input[type="radio"])')).toHaveText(['Mantener ambos', 'Omitir']);
  await page.getByRole('dialog').getByRole('button', { name: 'Continuar', exact: true }).click();
  await expect(queue(page)).toContainText('guardado como nuevo (1).txt');
});

test('sin write no hay botón, y un permiso retirado se explica en la cola', async ({ page }) => {
  // In someone else's Space: the owner of a Space keeps every permission whatever the entries say.
  const owner = await userWithFolder();
  const user = await userWithFolder();
  await setAce(owner.token, owner.docs, user.id, { allow: ['read', 'write'] });
  await openDocs(page, { userName: user.userName, docs: owner.docs });
  await expect(uploadButton(page)).toBeVisible();

  await setAce(owner.token, owner.docs, user.id, { allow: ['read'] });
  await choose(page, file('a.txt', 10));

  await expect(queue(page)).toContainText('No tienes permiso para subir aquí');
  await page.reload();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Docs');
  await expect(uploadButton(page)).toHaveCount(0);
});

test('410 upload_gone no se reintenta ni ofrece Reintentar, y no queda nada almacenado', async ({ page }) => {
  const user = await userWithFolder();
  await openDocs(page, user);
  let patches = 0;
  await page.route('**/uploads/**', async (route) => {
    if (route.request().method() !== 'PATCH') return route.fallback();
    patches++;
    await route.fulfill({ status: 410, headers: { 'Tus-Resumable': '1.0.0', 'Upload-Error': 'upload_gone' } });
  });

  await choose(page, file('x.bin', 100));

  await expect(queue(page)).toContainText('La subida ya no existe en el servidor');
  await expect(queue(page).getByRole('button', { name: 'Quitar x.bin', exact: true })).toBeVisible();
  await expect(queue(page).getByRole('button', { name: 'Reintentar x.bin', exact: true })).toHaveCount(0);
  expect(patches).toBe(1);
  await nothingStored(page);
});
