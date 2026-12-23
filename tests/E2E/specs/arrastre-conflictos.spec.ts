import { createHash } from 'node:crypto';
import { mkdirSync, utimesSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import type { Browser, Page, TestInfo } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { expectNoA11yViolations } from '../support/axe';
import { accessTokenFor, createActiveUser, userPassword } from '../support/identity';
import { api, childId, childIds, createFolder, jpeg, setAce, waitForThumbnail } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';

// Issue 0159: drag files and folders, name conflicts.
const main = (page: Page) => page.getByRole('main');
const names = (page: Page) => main(page).getByTestId('node-name');
const queue = (page: Page) => page.getByRole('region', { name: 'Subidas', exact: true });
const dialog = (page: Page) => page.getByRole('dialog');
const radios = (page: Page) => dialog(page).locator('label:has(input[type="radio"])');
const radio = (page: Page, name: string) => dialog(page).getByRole('radio', { name, exact: true });
const applyToAll = (page: Page) => dialog(page).getByRole('checkbox', { name: 'Aplicar a todos los conflictos', exact: true });
const proceed = (page: Page) => dialog(page).getByRole('button', { name: 'Continuar', exact: true });

async function userWithFolder(prefix = 'lucia', folder = 'Docs') {
  const user = await createActiveUser('user', prefix);
  const token = await accessTokenFor(user.userName, userPassword);
  const root = await personalRootNodeId(user.userName);
  const docs = await createFolder(token, root, folder);
  return { ...user, token, root, docs };
}

async function openFolder(page: Page, userName: string, folderId: string, name = 'Docs'): Promise<void> {
  await login(page, userName, userPassword);
  await page.goto(`/files/${folderId}`);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);
}

interface Upload {
  name: string;
  content: Buffer | string;
  /** Modification date of the file on disk. */
  modified?: Date;
}

/** A directory of the test in ASCII: without a UTF-8 locale Chromium cannot read a path with the accents of a title. */
const scratch = (info: TestInfo, name: string) => join(info.project.outputDir, info.testId, name);

/** Writes real files, so the browser reads their dates and, for a folder, their relative paths. */
function onDisk(directory: string, files: Upload[]): string[] {
  return files.map((file) => {
    const path = `${directory}/${file.name}`;
    mkdirSync(dirname(path), { recursive: true });
    writeFileSync(path, file.content);
    if (file.modified) utimesSync(path, file.modified, file.modified);
    return path;
  });
}

async function choose(page: Page, button: 'Subir ficheros' | 'Subir carpeta', files: string | string[]): Promise<void> {
  const chooser = page.waitForEvent('filechooser');
  await main(page).getByRole('button', { name: button, exact: true }).click();
  await (await chooser).setFiles(files);
}

type Tree = { [name: string]: string | Tree };

/**
 * Drops a tree through simulated entries: a script cannot build the entries of a folder, `webkitGetAsEntry` of a
 * synthetic DataTransfer answers null. Two entries per call of `readEntries`, as a browser that pages them.
 */
async function dropTree(page: Page, tree: Tree): Promise<void> {
  await main(page)
    .getByTestId('drop-zone')
    .evaluate((zone, content) => {
      const entry = (name: string, node: string | Tree): unknown =>
        typeof node === 'string'
          ? { isFile: true, isDirectory: false, name, file: (ok: (f: File) => void) => ok(new File([node], name)) }
          : {
              isFile: false,
              isDirectory: true,
              name,
              createReader: () => {
                const left = Object.entries(node).map(([childName, child]) => entry(childName, child));
                return { readEntries: (ok: (entries: unknown[]) => void) => ok(left.splice(0, 2)) };
              },
            };
      const items = Object.entries(content).map(([name, node]) => ({ kind: 'file', webkitGetAsEntry: () => entry(name, node), getAsFile: () => null }));
      const drop = new Event('drop', { bubbles: true, cancelable: true });
      Object.defineProperty(drop, 'dataTransfer', { value: { types: ['Files'], items, dropEffect: 'none' } });
      zone.dispatchEvent(drop);
    }, tree);
}

/** The owner of a shared folder uploads in a browser of their own. */
async function uploadAs(browser: Browser, owner: { userName: string; docs: string }, folder: string, files: string[]): Promise<void> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await openFolder(page, owner.userName, owner.docs, folder);
  await choose(page, 'Subir ficheros', files);
  await done(page, files.length);
  await context.close();
}

async function versionsOf(token: string, nodeId: string): Promise<{ id: string; size: number; isCurrent: boolean }[]> {
  const response = await api(token, 'GET', `/api/nodes/${nodeId}/versions`);
  expect(response.status).toBe(200);
  return (await response.json()) as { id: string; size: number; isCurrent: boolean }[];
}

async function sha256Of(page: Page, token: string, nodeId: string): Promise<string> {
  const ticket = (await (await api(token, 'POST', `/api/nodes/${nodeId}/content-tickets`, { disposition: 'attachment' })).json()) as { url: string };
  const response = await page.request.get(ticket.url);
  expect(response.status()).toBe(200);
  return createHash('sha256').update(await response.body()).digest('hex');
}

const sha256 = (content: Buffer | string) => createHash('sha256').update(content).digest('hex');
const done = (page: Page, count: number) => expect(queue(page)).toContainText(`${count} de ${count} ficheros`);

async function axeInBothThemes(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

test('arrastrar una carpeta la recrea, también las carpetas vacías', async ({ page }) => {
  const user = await userWithFolder();
  await openFolder(page, user.userName, user.docs);

  await dropTree(page, { Viaje: { dia1: { 'a.jpg': 'uno' }, dia2: { 'b.jpg': 'dos' }, pendiente: {} } });

  await done(page, 2);
  await expect(names(page)).toHaveText(['Viaje']);
  const trip = await childId(user.token, user.docs, 'Viaje');
  expect([...(await childIds(user.token, trip)).keys()].sort()).toEqual(['dia1', 'dia2', 'pendiente']);
  expect([...(await childIds(user.token, await childId(user.token, trip, 'dia1'))).keys()]).toEqual(['a.jpg']);
  expect([...(await childIds(user.token, await childId(user.token, trip, 'dia2'))).keys()]).toEqual(['b.jpg']);
  expect((await childIds(user.token, await childId(user.token, trip, 'pendiente'))).size).toBe(0);
});

test('soltar ficheros los sube, y soltar fuera de la zona no abre nada', async ({ page }) => {
  const user = await userWithFolder();
  await openFolder(page, user.userName, user.docs);
  await expect(main(page).getByTestId('drop-zone')).toBeVisible();
  const data = await page.evaluateHandle(() => {
    const transfer = new DataTransfer();
    transfer.items.add(new File(['hola'], 'suelto.txt', { type: 'text/plain' }));
    return transfer;
  });

  const prevented = await page.locator('header').evaluate((header, transfer) => {
    const drop = new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: transfer });
    header.dispatchEvent(drop);
    return drop.defaultPrevented;
  }, data);
  expect(prevented).toBe(true);
  await main(page).getByTestId('drop-zone').dispatchEvent('drop', { dataTransfer: data });

  await done(page, 1);
  await expect(names(page)).toHaveText(['suelto.txt']);
});

test('«Mantener ambos» con «Aplicar a todos» no vuelve a preguntar', async ({ page }, info) => {
  const user = await userWithFolder();
  await openFolder(page, user.userName, user.docs);
  const first = onDisk(scratch(info, 'primero'), [{ name: 'a.pdf', content: 'a1' }, { name: 'b.pdf', content: 'b1' }]);
  await choose(page, 'Subir ficheros', first);
  await done(page, 2);
  await queue(page).getByRole('button', { name: 'Quitar terminadas', exact: true }).click();

  await choose(page, 'Subir ficheros', onDisk(scratch(info, 'segundo'), [{ name: 'a.pdf', content: 'a2' }, { name: 'b.pdf', content: 'b2' }, { name: 'c.pdf', content: 'c2' }]));
  await expect(dialog(page)).toContainText('a.pdf');
  await radio(page, 'Mantener ambos').check();
  await applyToAll(page).check();
  await proceed(page).click();

  await expect(dialog(page)).toHaveCount(0);
  await done(page, 3);
  await expect(queue(page)).toContainText('guardado como a (1).pdf');
  await expect(names(page)).toHaveText(['a (1).pdf', 'a.pdf', 'b (1).pdf', 'b.pdf', 'c.pdf']);
});

test('por defecto es «Nueva Versión», y un fichero más antiguo pasa a ser el actual, sin avisos', async ({ page }, info) => {
  const user = await userWithFolder();
  await openFolder(page, user.userName, user.docs);
  const red = await jpeg(page, '#ff0000');
  const blue = await jpeg(page, '#0000ff');
  await choose(page, 'Subir ficheros', onDisk(scratch(info, 'nueva'), [{ name: 'foto.jpg', content: red, modified: new Date('2026-05-02') }]));
  await done(page, 1);
  await queue(page).getByRole('button', { name: 'Quitar terminadas', exact: true }).click();

  await choose(page, 'Subir ficheros', onDisk(scratch(info, 'antigua'), [{ name: 'foto.jpg', content: blue, modified: new Date('2020-01-01') }]));
  await expect(radio(page, 'Nueva Versión')).toBeChecked();
  await expect(dialog(page)).not.toContainText(/anterior|Hacerla actual/);
  await proceed(page).click();

  await done(page, 1);
  await expect(queue(page)).not.toContainText(/anterior|Hacerla actual/);
  await expect(names(page)).toHaveText(['foto.jpg']);
  const id = await childId(user.token, user.docs, 'foto.jpg');
  const versions = await versionsOf(user.token, id);
  expect(versions.filter((v) => v.isCurrent).map((v) => v.size)).toEqual([blue.length]);
  expect(versions).toHaveLength(2);
  expect(await sha256Of(page, user.token, id)).toBe(sha256(blue));

  await waitForThumbnail(user.token, id);
  await page.reload();
  await names(page).first().click();
  const image = dialog(page).getByTestId('preview-image');
  await expect(image).toHaveAttribute('src', /^blob:/);
  await expect
    .poll(() =>
      image.evaluate((img: HTMLImageElement) => {
        if (!img.complete || img.naturalWidth === 0) return 'loading';
        const context = Object.assign(document.createElement('canvas'), { width: 1, height: 1 }).getContext('2d')!;
        context.drawImage(img, 0, 0, 1, 1);
        const [r, , b] = context.getImageData(0, 0, 1, 1).data;
        return b > r ? 'blue' : 'red';
      }),
    )
    .toBe('blue');
});

test('con write y sin restore, «Nueva Versión» de un fichero antiguo también pasa a ser la actual', async ({ page, browser }, info) => {
  const owner = await userWithFolder('lucia', 'Fotos familia');
  const pablo = await userWithFolder('pablo');
  const uploaded = onDisk(scratch(info, 'actual'), [{ name: 'foto.jpg', content: 'la de la familia', modified: new Date('2026-05-02') }]);
  await uploadAs(browser, owner, 'Fotos familia', uploaded);
  await setAce(owner.token, owner.docs, pablo.id, { allow: ['read', 'write'] });

  await openFolder(page, pablo.userName, owner.docs, 'Fotos familia');
  await choose(page, 'Subir ficheros', onDisk(scratch(info, 'vieja'), [{ name: 'foto.jpg', content: 'la de 2020', modified: new Date('2020-01-01') }]));
  await expect(radio(page, 'Nueva Versión')).toBeChecked();
  await proceed(page).click();
  await done(page, 1);

  const id = await childId(owner.token, owner.docs, 'foto.jpg');
  const versions = await versionsOf(owner.token, id);
  expect(versions.map((v) => [v.size, v.isCurrent]).sort()).toEqual([['la de 2020'.length, true], ['la de la familia'.length, false]].sort());
  expect(await sha256Of(page, owner.token, id)).toBe(sha256('la de 2020'));
});

test('contra una carpeta solo se ofrece «Mantener ambos» u «Omitir»', async ({ page }, info) => {
  const user = await userWithFolder();
  await createFolder(user.token, user.docs, 'notas');
  await openFolder(page, user.userName, user.docs);

  await choose(page, 'Subir ficheros', onDisk(scratch(info, 'f'), [{ name: 'notas', content: 'x' }]));

  await expect(radios(page)).toHaveText(['Mantener ambos', 'Omitir']);
  await radio(page, 'Omitir').check();
  await proceed(page).click();
  await expect(queue(page)).toContainText('1 omitido');
  expect([...(await childIds(user.token, user.docs)).keys()]).toEqual(['notas']);
});

test('un nombre ocupado por algo que no se puede ver no muestra nada de ello', async ({ page, browser }, info) => {
  const owner = await userWithFolder('lucia', 'Buzón');
  const pablo = await userWithFolder('pablo');
  await uploadAs(browser, owner, 'Buzón', onDisk(scratch(info, 'secreto'), [{ name: 'oculto.txt', content: 'un secreto muy largo' }]));
  await setAce(owner.token, owner.docs, pablo.id, { allow: ['read', 'write'] });
  await setAce(owner.token, await childId(owner.token, owner.docs, 'oculto.txt'), pablo.id, { deny: ['read'] });
  await openFolder(page, pablo.userName, owner.docs, 'Buzón');

  const lookup = page.waitForResponse((r) => r.url().endsWith('/path-lookup'));
  await choose(page, 'Subir ficheros', onDisk(scratch(info, 'mio'), [{ name: 'oculto.txt', content: 'otra cosa' }]));

  expect(await (await lookup).json()).toEqual({ results: [{ path: 'oculto.txt', status: 'exists_hidden' }] });
  await expect(radios(page)).toHaveText(['Mantener ambos', 'Omitir']);
  await expect(dialog(page)).not.toContainText(/secreto|\d+ (B|kB)/);
  await proceed(page).click();
  await expect(queue(page)).toContainText('guardado como oculto (1).txt');
});

test('con teclado: «Subir carpeta» y resolver el conflicto; axe en los dos temas', async ({ page }, info) => {
  const user = await userWithFolder();
  await openFolder(page, user.userName, user.docs);
  const directory = scratch(info, 'Viaje');
  onDisk(directory, [{ name: 'dia1/a.jpg', content: 'uno' }, { name: 'dia2/b.jpg', content: 'dos' }]);
  await choose(page, 'Subir carpeta', directory);
  await done(page, 2);
  await queue(page).getByRole('button', { name: 'Quitar terminadas', exact: true }).click();

  const button = main(page).getByRole('button', { name: 'Subir carpeta', exact: true });
  await button.focus();
  const chooser = page.waitForEvent('filechooser');
  await page.keyboard.press('Enter');
  await (await chooser).setFiles(directory);

  // The browser gives the files of a folder in no particular order: either conflict may come first.
  await expect(dialog(page)).toContainText(/Viaje\/dia[12]\/[ab]\.jpg/);
  await axeInBothThemes(page, 'diálogo de conflictos');
  await expect(radio(page, 'Nueva Versión')).toBeFocused();
  await page.keyboard.press('ArrowDown');
  await expect(radio(page, 'Mantener ambos')).toBeChecked();
  await page.keyboard.press('Tab');
  await expect(applyToAll(page)).toBeFocused();
  await page.keyboard.press('Space');
  await page.keyboard.press('Tab');
  await expect(proceed(page)).toBeFocused();
  await page.keyboard.press('Enter');

  await expect(dialog(page)).toHaveCount(0);
  await done(page, 2);
  const trip = await childId(user.token, user.docs, 'Viaje');
  const day = await childId(user.token, trip, 'dia1');
  expect([...(await childIds(user.token, day)).keys()].sort()).toEqual(['a (1).jpg', 'a.jpg']);
});
