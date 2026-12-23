import type { Locator, Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { assignSpaceToAdmin, createSpace, uniqueName } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { accessTokenFor, createActiveUser, superadmin, userPassword, type Role } from '../support/identity';
import { api, childId, childIds, createFolder, setAce } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';
import { uploadFiles } from '../support/uploads';

// Issue 0155: create, rename, move (also between Spaces) and send to the trash from the explorer.
const main = (page: Page) => page.getByRole('main');
const names = (page: Page) => main(page).getByTestId('node-name');
const row = (page: Page, name: string) =>
  main(page).getByTestId('node-row').filter({ has: page.getByTestId('node-name').getByText(name, { exact: true }) });
const dialog = (page: Page) => page.getByRole('dialog');
const confirmation = (page: Page) => page.getByRole('alertdialog');
const notice = (page: Page, text: string | RegExp) => page.locator('dc-notice').getByText(text);
const menuItems = (page: Page) => page.getByRole('menuitem');
const pickerFolders = (page: Page) => dialog(page).getByTestId('picker-name');
const pickerFolder = (page: Page, name: string) =>
  dialog(page).getByTestId('picker-folder').filter({ has: page.getByTestId('picker-name').getByText(name, { exact: true }) });
const pickerLocation = (page: Page) => dialog(page).getByTestId('picker-location');
const pickerConfirm = (page: Page) => dialog(page).getByTestId('picker-confirm');
const otherSpaceWarning = 'Se moverá a otro Espacio: cambian su cuota, su política de versionado y quién tiene acceso';

async function userWithToken(prefix: string, role: Role = 'user') {
  const user = await createActiveUser(role, prefix);
  return { ...user, token: await accessTokenFor(user.userName, userPassword), root: await personalRootNodeId(user.userName) };
}

async function spaceName(token: string, rootNodeId: string): Promise<string> {
  const spaces = (await (await api(token, 'GET', '/api/spaces')).json()) as { name: string; rootNodeId: string }[];
  return spaces.find((s) => s.rootNodeId === rootNodeId)!.name;
}

/** A Space without versioning owned by `ownerId`, created by the superadmin. */
async function spaceWithoutHistory(ownerId: string, quotaBytes?: number) {
  const root = await accessTokenFor(superadmin.userName, superadmin.password);
  const name = uniqueName('Fotos familia');
  const response = await api(root, 'POST', '/api/spaces', {
    name,
    ownerUserId: ownerId,
    versioning: { enabled: false },
    quotaBytes,
  });
  expect(response.status).toBe(201);
  return { ...((await response.json()) as { rootNodeId: string }), name };
}

async function openFolder(page: Page, nodeId: string, heading: string): Promise<void> {
  await page.goto(`/files/${nodeId}`);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(heading);
}

/** An upload of this tab that ends when the test says: its end makes the folder be read again. */
async function holdUpload(page: Page): Promise<() => void> {
  let release!: () => void;
  const released = new Promise<void>((resolve) => (release = resolve));
  await page.route('**/uploads/**', async (route) => {
    if (route.request().method() === 'PATCH') await released;
    await route.fallback();
  });
  await main(page)
    .getByTestId('upload-input')
    .setInputFiles({ name: 'z.bin', mimeType: 'application/octet-stream', buffer: Buffer.from('z') });
  return release;
}

/** Turns the wheel where the pointer is until the row shows. */
async function scrollToRow(page: Page, name: string): Promise<void> {
  await expect(async () => {
    await page.mouse.wheel(0, 600);
    await expect(row(page, name)).toBeInViewport({ timeout: 250 });
  }).toPass();
}

async function chooseInMenu(page: Page, name: string, action: string): Promise<void> {
  await row(page, name).getByRole('button', { name: `Acciones de ${name}`, exact: true }).click();
  await page.getByRole('menuitem', { name: action, exact: true }).click();
}

async function expectAccessibleInBothThemes(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

/** Presses Tab until the element has the focus. */
async function tabTo(page: Page, target: Locator): Promise<void> {
  await expect(target).toBeVisible();
  await expect(async () => {
    await page.keyboard.press('Tab');
    await expect(target).toBeFocused({ timeout: 100 });
  }).toPass({ intervals: [0], timeout: 30_000 });
}

test.describe('Acciones del explorador @mobile', () => {
  test('crear y renombrar sin recargar la página', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    await login(page, lucia.userName, userPassword);
    await openFolder(page, docs, 'Docs');
    let loads = 0;
    page.on('load', () => loads++);

    await main(page).getByRole('button', { name: 'Nueva carpeta', exact: true }).click();
    await expectAccessibleInBothThemes(page, 'el diálogo de nombre');
    await dialog(page).getByLabel('Nombre').fill('Facturas');
    await dialog(page).getByRole('button', { name: 'Crear', exact: true }).click();
    await expect(names(page)).toHaveText(['Facturas']);

    await chooseInMenu(page, 'Facturas', 'Renombrar');
    await expect(dialog(page).getByLabel('Nombre')).toHaveValue('Facturas');
    await dialog(page).getByLabel('Nombre').fill('Facturas 2024');
    await dialog(page).getByRole('button', { name: 'Renombrar', exact: true }).click();
    await expect(names(page)).toHaveText(['Facturas 2024']);
    expect(loads).toBe(0);
  });

  test('el menú abierto sigue en su elemento cuando la carpeta se vuelve a leer', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    const first = await createFolder(lucia.token, docs, 'a');
    for (const name of ['b', 'c']) await createFolder(lucia.token, docs, name);
    await login(page, lucia.userName, userPassword);
    await openFolder(page, docs, 'Docs');
    await expect(names(page)).toHaveText(['a', 'b', 'c']);
    const release = await holdUpload(page);
    await row(page, 'b').getByRole('button', { name: 'Acciones de b', exact: true }).click();
    const rename = page.getByRole('menuitem', { name: 'Renombrar', exact: true });
    await expect(rename).toBeVisible();

    // Another session takes away the folder before «b», which moves it up.
    expect((await api(lucia.token, 'DELETE', `/api/nodes/${first}`)).ok).toBe(true);
    release();
    await expect(names(page)).toHaveText(['b', 'c', 'z.bin']);

    await rename.click();
    await expect(dialog(page).getByLabel('Nombre')).toHaveValue('b');
  });

  test('el elemento arrastrado llega a una carpeta a la que hay que desplazarse', async ({ page, isMobile }) => {
    test.skip(isMobile, 'Arrastrar con el ratón; en el móvil la alternativa es «Mover a…»');
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    const folders = Array.from({ length: 70 }, (_, i) => `c${String(i + 1).padStart(2, '0')}`);
    let last = '';
    for (const name of folders) last = await createFolder(lucia.token, docs, name);
    await uploadFiles(lucia.token, docs, [{ path: 'a.txt', content: Buffer.from('a') }]);
    await login(page, lucia.userName, userPassword);
    await openFolder(page, docs, 'Docs');
    await expect(names(page).first()).toHaveText('a.txt');

    const from = (await row(page, 'a.txt').getByTestId('node-name').boundingBox())!;
    const x = from.x + from.width / 2;
    await page.mouse.move(x, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(x, from.y + 3 * from.height, { steps: 5 });
    await expect(page.locator('.cdk-drag-preview')).toBeVisible();
    await scrollToRow(page, 'c70');
    // The row it left is far above what is drawn, and the drag goes on.
    await expect(row(page, 'c01')).toHaveCount(0);
    await expect(page.locator('.cdk-drag-preview')).toBeVisible();
    const to = (await row(page, 'c70').boundingBox())!;
    await page.mouse.move(to.x + to.width / 2, to.y + to.height / 2, { steps: 5 });
    await page.mouse.up();

    await expect.poll(async () => [...(await childIds(lucia.token, last)).keys()]).toEqual(['a.txt']);
    expect([...(await childIds(lucia.token, docs)).keys()].sort()).toEqual(folders);
    await expect(row(page, 'c70')).toBeVisible();
    await expect(page.locator('.cdk-drag-preview')).toHaveCount(0);
  });

  test('una recarga durante un arrastre no cambia qué elemento se mueve', async ({ page, isMobile }) => {
    test.skip(isMobile, 'Arrastrar con el ratón; en el móvil la alternativa es «Mover a…»');
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    const target = await createFolder(lucia.token, docs, 'd');
    for (const name of ['b', 'c']) await createFolder(lucia.token, docs, name);
    await login(page, lucia.userName, userPassword);
    await openFolder(page, docs, 'Docs');
    await expect(names(page)).toHaveText(['b', 'c', 'd']);
    const release = await holdUpload(page);
    // The panel of the upload pushes the list: positions are read once it shows.
    await expect(page.getByRole('region', { name: 'Subidas' })).toBeVisible();

    await row(page, 'd').scrollIntoViewIfNeeded();
    const from = (await row(page, 'c').getByTestId('node-name').boundingBox())!;
    await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(from.x + from.width / 2, from.y + 2 * from.height, { steps: 5 });
    await expect(page.locator('.cdk-drag-preview')).toBeVisible();

    // Another session creates a folder that sorts before the dragged one; then the folder is read again.
    await createFolder(lucia.token, docs, 'a');
    const read = page.waitForResponse((response) => response.url().includes(`/api/nodes/${docs}/children`));
    release();
    await (await read).finished();
    await row(page, 'd').scrollIntoViewIfNeeded();
    const to = (await row(page, 'd').boundingBox())!;
    await page.mouse.move(to.x + to.width / 2, to.y + to.height / 2, { steps: 5 });
    await page.mouse.up();

    await expect(names(page)).toHaveText(['a', 'b', 'd', 'z.bin']);
    expect([...(await childIds(lucia.token, target)).keys()]).toEqual(['c']);
  });

  test('un nombre en conflicto no cambia nada', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    await uploadFiles(lucia.token, docs, ['a.txt', 'b.txt'].map((path) => ({ path, content: Buffer.from(path) })));
    await login(page, lucia.userName, userPassword);
    await openFolder(page, docs, 'Docs');
    await expect(names(page)).toHaveText(['a.txt', 'b.txt']);

    await chooseInMenu(page, 'b.txt', 'Renombrar');
    await dialog(page).getByLabel('Nombre').fill('A.TXT');
    await dialog(page).getByRole('button', { name: 'Renombrar', exact: true }).click();

    await expect(dialog(page).getByRole('alert')).toHaveText('Ya existe un elemento con ese nombre');
    await dialog(page).getByRole('button', { name: 'Cancelar', exact: true }).click();
    await expect(names(page)).toHaveText(['a.txt', 'b.txt']);
    expect([...(await childIds(lucia.token, docs)).keys()].sort()).toEqual(['a.txt', 'b.txt']);
  });

  test('mover a otro Espacio avisa y pide confirmar las Versiones afectadas', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const trips = await createFolder(lucia.token, lucia.root, 'Viajes');
    for (const content of ['uno', 'dos y medio']) {
      await uploadFiles(lucia.token, trips, [{ path: 'plan.txt', content: Buffer.from(content) }]);
    }
    const family = await spaceWithoutHistory(lucia.id);
    await login(page, lucia.userName, userPassword);
    await openFolder(page, lucia.root, await spaceName(lucia.token, lucia.root));

    await chooseInMenu(page, 'Viajes', 'Mover a…');
    await pickerFolder(page, family.name).click();
    await expect(pickerLocation(page)).toHaveText(family.name);
    await pickerConfirm(page).click();
    await expect(confirmation(page)).toContainText(otherSpaceWarning);
    await expectAccessibleInBothThemes(page, 'el aviso de cambio de Espacio');
    await confirmation(page).getByRole('button', { name: 'Mover', exact: true }).click();
    await expect(confirmation(page)).toContainText('Afecta a 1 Versión anterior.');
    await confirmation(page).getByRole('button', { name: 'Mover igualmente', exact: true }).click();

    await expect(notice(page, `Se ha movido «Viajes» a «${family.name}»`)).toBeVisible();
    await expect(row(page, 'Viajes')).toHaveCount(0);
    await openFolder(page, family.rootNodeId, family.name);
    await expect(names(page)).toHaveText(['Viajes']);
  });

  test('si no cabe en el destino dice cuánto falta y no se mueve', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const trips = await createFolder(lucia.token, lucia.root, 'Viajes');
    await uploadFiles(lucia.token, trips, [{ path: 'video.bin', content: Buffer.alloc(4096, 1) }]);
    const family = await spaceWithoutHistory(lucia.id, 1024);
    await login(page, lucia.userName, userPassword);
    await openFolder(page, lucia.root, await spaceName(lucia.token, lucia.root));

    await chooseInMenu(page, 'Viajes', 'Mover a…');
    await pickerFolder(page, family.name).click();
    await expect(pickerLocation(page)).toHaveText(family.name);
    await pickerConfirm(page).click();
    await confirmation(page).getByRole('button', { name: 'Mover', exact: true }).click();

    await expect(notice(page, /No cabe en el Espacio destino: faltan \d/)).toBeVisible();
    await expect(row(page, 'Viajes')).toHaveCount(1);
    expect((await childIds(lucia.token, lucia.root)).has('Viajes')).toBe(true);
  });

  test('un admin no puede llevarse el contenido de un Espacio que solo administra', async ({ page }) => {
    const marta = await userWithToken('marta', 'admin');
    const pablo = await createActiveUser('user', 'pablo');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const trips = await createSpace(root, uniqueName('Viajes Pablo'), pablo.id);
    await createFolder(await accessTokenFor(pablo.userName, userPassword), trips.rootNodeId, 'Roma');
    await assignSpaceToAdmin(root, marta.id, trips.id);
    await login(page, marta.userName, userPassword);
    await openFolder(page, trips.rootNodeId, trips.name);
    const own = await spaceName(marta.token, marta.root);

    await chooseInMenu(page, 'Roma', 'Mover a…');
    await pickerFolder(page, own).click();
    await expect(pickerLocation(page)).toHaveText(own);
    await pickerConfirm(page).click();
    await confirmation(page).getByRole('button', { name: 'Mover', exact: true }).click();

    await expect(notice(page, 'Solo el superadmin puede mover este contenido a ese Espacio')).toBeVisible();
    await expect(names(page)).toHaveText(['Roma']);
  });

  test('sin delete el selector no ofrece otros Espacios y el servidor lo deniega', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const trips = await createFolder(lucia.token, lucia.root, 'Viajes');
    await createFolder(lucia.token, lucia.root, 'Otros');
    const pablo = await userWithToken('pablo');
    await setAce(lucia.token, lucia.root, pablo.id, { allow: ['read', 'write'] });
    await setAce(lucia.token, trips, pablo.id, { allow: ['read', 'write', 'move'] });
    const origin = await spaceName(lucia.token, lucia.root);
    const own = await spaceName(pablo.token, pablo.root);
    await login(page, pablo.userName, userPassword);
    await openFolder(page, lucia.root, origin);

    await chooseInMenu(page, 'Viajes', 'Mover a…');
    await expect(pickerFolders(page)).toHaveText([origin]);
    await pickerFolder(page, origin).click();
    await expect(pickerFolders(page)).toHaveText(['Otros']);
    await dialog(page).getByRole('button', { name: 'Cancelar', exact: true }).click();
    await expect(dialog(page)).toHaveCount(0);

    // The permission disappears between choosing the destination and confirming: the server has the last word.
    await setAce(lucia.token, trips, pablo.id, { allow: ['read', 'write', 'move', 'delete'] });
    await chooseInMenu(page, 'Viajes', 'Mover a…');
    await pickerFolder(page, own).click();
    await expect(pickerLocation(page)).toHaveText(own);
    await pickerConfirm(page).click();
    await expect(confirmation(page)).toContainText(otherSpaceWarning);
    await setAce(lucia.token, trips, pablo.id, { allow: ['read', 'write', 'move'] });
    const answer = page.waitForResponse((response) => response.request().method() === 'PATCH');
    await confirmation(page).getByRole('button', { name: 'Mover', exact: true }).click();

    expect((await (await answer).json()).code).toBe('node_action_denied');
    await expect(notice(page, 'No tienes permiso para sacar este contenido de su Espacio')).toBeVisible();
    await expect(row(page, 'Viajes')).toHaveCount(1);
  });

  test('con solo read no hay acciones y la API responde 403', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    await uploadFiles(lucia.token, docs, [{ path: 'a.txt', content: Buffer.from('a') }]);
    const pablo = await userWithToken('pablo');
    await setAce(lucia.token, docs, pablo.id, { allow: ['read'] });
    await login(page, pablo.userName, userPassword);
    await openFolder(page, docs, 'Docs');
    await expect(names(page)).toHaveText(['a.txt']);

    const permissions = page.waitForResponse((response) => response.url().endsWith('/permissions/mine'));
    await row(page, 'a.txt').getByRole('button', { name: 'Acciones de a.txt', exact: true }).click();
    await permissions;

    await expect(menuItems(page)).toHaveText(['Abrir', 'Vista previa', 'Descargar']);
    await expect(main(page).getByRole('button', { name: 'Nueva carpeta', exact: true })).toHaveCount(0);
    const file = await childId(pablo.token, docs, 'a.txt');
    expect((await api(pablo.token, 'PATCH', `/api/nodes/${file}`, { name: 'b.txt' })).status).toBe(403);
    expect((await api(pablo.token, 'PATCH', `/api/nodes/${file}`, { parentId: pablo.root })).status).toBe(403);
    expect((await api(pablo.token, 'DELETE', `/api/nodes/${file}`)).status).toBe(403);
  });

  test('mover un fichero usando solo el teclado', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    const archive = await createFolder(lucia.token, lucia.root, 'Archivo');
    await uploadFiles(lucia.token, docs, [{ path: 'a.txt', content: Buffer.from('a') }]);
    const origin = await spaceName(lucia.token, lucia.root);
    await login(page, lucia.userName, userPassword);
    await openFolder(page, docs, 'Docs');

    await tabTo(page, row(page, 'a.txt').getByRole('button', { name: 'Acciones de a.txt', exact: true }));
    await page.keyboard.press('Enter');
    const move = page.getByRole('menuitem', { name: 'Mover a…', exact: true });
    await expect(move).toBeVisible();
    await expect(async () => {
      await page.keyboard.press('ArrowDown');
      await expect(move).toBeFocused({ timeout: 100 });
    }).toPass({ intervals: [0] });
    await page.keyboard.press('Enter');
    await tabTo(page, pickerFolder(page, origin));
    await page.keyboard.press('Enter');
    await expect(pickerFolders(page)).toHaveText(['Archivo', 'Docs']);
    await expectAccessibleInBothThemes(page, 'el selector de carpeta');
    await tabTo(page, pickerFolder(page, 'Archivo'));
    await page.keyboard.press('Enter');
    await expect(pickerLocation(page)).toHaveText('Archivo');
    await expect(pickerConfirm(page)).toBeEnabled();
    await tabTo(page, pickerConfirm(page));
    await page.keyboard.press('Enter');

    await expect(notice(page, 'Se ha movido «a.txt» a «Archivo»')).toBeVisible();
    await expect(row(page, 'a.txt')).toHaveCount(0);
    expect([...(await childIds(lucia.token, archive)).keys()]).toEqual(['a.txt']);
  });

  test('arrastrar a una carpeta de la lista o de las migas mueve el elemento', async ({ page, isMobile }) => {
    test.skip(isMobile, 'Arrastrar con el ratón; en el móvil la alternativa es «Mover a…»');
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    const archive = await createFolder(lucia.token, docs, 'Archivo');
    await uploadFiles(lucia.token, docs, ['a.txt', 'b.txt'].map((path) => ({ path, content: Buffer.from(path) })));
    const origin = await spaceName(lucia.token, lucia.root);
    await login(page, lucia.userName, userPassword);
    await openFolder(page, docs, 'Docs');
    await expect(names(page)).toHaveText(['a.txt', 'Archivo', 'b.txt']);

    const drag = async (name: string, target: Locator) => {
      const from = (await row(page, name).getByTestId('node-name').boundingBox())!;
      const to = (await target.boundingBox())!;
      await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
      await page.mouse.down();
      await page.mouse.move(to.x + to.width / 2, to.y + to.height / 2, { steps: 10 });
      await page.mouse.up();
    };
    await drag('a.txt', row(page, 'Archivo'));
    await expect(names(page)).toHaveText(['Archivo', 'b.txt']);
    expect([...(await childIds(lucia.token, archive)).keys()]).toEqual(['a.txt']);

    await drag('b.txt', page.getByRole('navigation', { name: 'Ruta de navegación' }).getByRole('link', { name: origin, exact: true }));
    await expect(names(page)).toHaveText(['Archivo']);
    expect((await childIds(lucia.token, lucia.root)).has('b.txt')).toBe(true);
    await expect(page).toHaveURL(new RegExp(`/files/${docs}$`));
  });

  test('enviar varios elementos a la papelera informa de cada uno', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const docs = await createFolder(lucia.token, lucia.root, 'Docs');
    await uploadFiles(lucia.token, docs, ['a.txt', 'b.txt'].map((path) => ({ path, content: Buffer.from(path) })));
    await login(page, lucia.userName, userPassword);
    await openFolder(page, docs, 'Docs');

    for (const name of ['a.txt', 'b.txt']) await row(page, name).getByRole('checkbox').check();
    await main(page).getByRole('button', { name: 'Enviar a la papelera', exact: true }).click();
    await expectAccessibleInBothThemes(page, 'la confirmación de papelera');
    await confirmation(page).getByRole('button', { name: 'Enviar a la papelera', exact: true }).click();

    await expect(dialog(page).getByTestId('result')).toHaveText([/a\.txt\s*:\s*En la papelera/, /b\.txt\s*:\s*En la papelera/]);
    await expectAccessibleInBothThemes(page, 'el resultado por elemento');
    await dialog(page).getByRole('button', { name: 'Cerrar', exact: true }).click();
    await expect(main(page)).toContainText('Esta carpeta está vacía');
    expect((await childIds(lucia.token, docs)).size).toBe(0);
  });
});

/**
 * Real touch input, through the protocol: a synthetic pointer event would not make the browser decide about the click.
 * After a long press a browser may send a `click` or not. Headless Chromium sends it when the touch events are
 * dispatched one by one, however long the finger stays, and does not when it synthesizes the whole gesture, as a
 * phone does once it takes it for a long press. The explorer has to cope with both.
 */
async function touchOn(page: Page, target: Locator) {
  await expect(target).toBeVisible();
  const box = (await target.boundingBox())!;
  const point = { x: box.x + box.width / 2, y: box.y + box.height / 2 };
  const session = await page.context().newCDPSession(page);
  const start = () => session.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [point] });
  const end = () => session.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  return {
    start,
    end,
    tap: async () => {
      await start();
      await end();
    },
    hold: (duration: number) => session.send('Input.synthesizeTapGesture', { ...point, duration, gestureSourceType: 'touch' }),
  };
}

test.describe('Pulsación larga en el explorador @mobile', () => {
  // Without `move` a row cannot be dragged, so nothing but the next touch can end the long press.
  for (const actions of [
    ['read', 'delete'],
    ['read', 'move', 'delete'],
  ]) {
    for (const click of [true, false]) {
      const title = `selecciona sin abrir y el primer toque en la barra funciona (${actions.join(', ')}; ${click ? 'con' : 'sin'} click)`;
      test(title, async ({ page, isMobile }) => {
        test.skip(!isMobile, 'Solo con pantalla táctil');
        const owner = await userWithToken('marta');
        const reader = await userWithToken('nico');
        const folder = await createFolder(owner.token, owner.root, 'Compartida');
        await uploadFiles(owner.token, folder, [{ path: 'nota.txt', content: Buffer.from('hola') }]);
        await setAce(owner.token, folder, reader.id, { allow: actions });
        await login(page, reader.userName, userPassword);
        await openFolder(page, folder, 'Compartida');
        await expect(main(page).getByRole('button', { name: 'Acciones de nota.txt', exact: true })).toBeVisible();
        const selected = row(page, 'nota.txt').getByRole('checkbox');

        const press = await touchOn(page, row(page, 'nota.txt').getByTestId('node-name'));
        if (click) {
          await press.start();
          // Held until the row is selected, which is what the long press does.
          await expect(selected).toBeChecked();
          await press.end();
        } else {
          await press.hold(1_000);
        }
        await expect(selected).toBeChecked();
        await expect(dialog(page)).toHaveCount(0);

        const trash = main(page).getByRole('button', { name: 'Enviar a la papelera', exact: true });
        await (await touchOn(page, trash)).tap();

        await expect(confirmation(page)).toBeVisible();
        await expect(dialog(page)).toHaveCount(0);
        await expect(page).toHaveURL(`/files/${folder}`);
        await confirmation(page).getByRole('button', { name: 'Cancelar', exact: true }).click();
        await expect(selected).toBeChecked();
      });
    }
  }
});
