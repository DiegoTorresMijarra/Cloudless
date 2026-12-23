import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { expectNoA11yViolations } from '../support/axe';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api, childId, createFolder, setAce } from '../support/nodes';
import { login } from '../support/pages';
import { uniqueName } from '../support/authorization';
import { personalRootNodeId } from '../support/storage';
import { uploadFiles } from '../support/uploads';

// Issue 0160: the Versions of a File.
const main = (page: Page) => page.getByRole('main');
const panel = (page: Page) => page.getByRole('dialog', { name: 'Versiones de notas.txt', exact: true });
const versions = (page: Page) => panel(page).getByTestId('version');
const KB = 1024;

async function userWithDocs() {
  const user = await createActiveUser('user', 'vera');
  const token = await accessTokenFor(user.userName, userPassword);
  const docs = await createFolder(token, await personalRootNodeId(user.userName), 'Docs');
  return { ...user, token, docs };
}

/** Uploads the same name once per size: each one is a Version, the last one the current. */
async function history(token: string, folder: string, sizes: number[]): Promise<string> {
  for (const [index, size] of sizes.entries()) {
    await uploadFiles(token, folder, [{ path: 'notas.txt', content: Buffer.alloc(size, 97 + index) }]);
  }
  return childId(token, folder, 'notas.txt');
}

async function openVersions(page: Page, folder: string): Promise<void> {
  await page.goto(`/files/${folder}`);
  await main(page).getByRole('button', { name: 'Acciones de notas.txt', exact: true }).focus();
  await page.keyboard.press('Enter');
  const item = page.getByRole('menuitem', { name: 'Versiones', exact: true });
  await expect(item).toBeVisible();
  for (let i = 0; i < 12 && !(await item.evaluate((element) => element === document.activeElement)); i++) {
    await page.keyboard.press('ArrowDown');
  }
  await page.keyboard.press('Enter');
  await expect(panel(page)).toBeVisible();
}

async function axeInBothThemes(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

test.describe('Versiones @mobile', () => {
  test('restaurar la primera de tres, borrar la segunda y ver su contenido, con teclado y axe', async ({ page }) => {
    test.setTimeout(120_000);
    const user = await userWithDocs();
    await history(user.token, user.docs, [KB, 2 * KB, 3 * KB]);
    await login(page, user.userName, userPassword);
    await openVersions(page, user.docs);

    await expect(versions(page)).toHaveCount(3);
    await expect(versions(page).nth(0)).toContainText('Actual');
    await expect(versions(page).nth(0).getByTestId('version-delete')).toHaveCount(0);
    await expect(versions(page).nth(2)).toContainText('1 KB');
    await axeInBothThemes(page, 'versiones');

    await versions(page).nth(2).getByTestId('version-preview').click();
    const preview = page.getByRole('dialog', { name: 'notas.txt', exact: true });
    await expect(preview.getByTestId('preview-download')).toBeVisible();
    await expect(preview.getByTestId('preview-next')).toHaveCount(0);
    await page.keyboard.press('Escape');
    await expect(versions(page).nth(2).getByTestId('version-preview')).toBeFocused();

    const download = page.waitForEvent('download');
    await versions(page).nth(2).getByTestId('version-download').click();
    expect((await (await download).createReadStream().then((stream) => stream.toArray())).join('').length).toBe(KB);

    await versions(page).nth(2).getByTestId('version-restore').click();
    await expect(versions(page)).toHaveCount(4);
    await expect(versions(page).nth(0)).toContainText('Actual');
    await expect(versions(page).nth(0)).toContainText('Restaurada de la Versión del');
    await expect(versions(page).nth(0)).toContainText('1 KB');
    await expect(versions(page).nth(0)).toBeFocused();

    // Newest first: the restored one, then 3 KB, 2 KB and 1 KB.
    await versions(page).nth(2).getByTestId('version-delete').click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Borrar', exact: true }).click();
    await expect(versions(page)).toHaveCount(3);
    await expect(versions(page).filter({ hasText: '2 KB' })).toHaveCount(0);

    await panel(page).getByRole('button', { name: 'Cerrar', exact: true }).click();
    await expect(main(page).getByRole('button', { name: 'Acciones de notas.txt', exact: true })).toBeFocused();
    await expect(main(page).getByRole('listitem').filter({ hasText: 'notas.txt' })).toContainText('1 KB');
  });

  test('con el Espacio lleno se dice cuánto falta y no cambia nada', async ({ page }) => {
    const user = await userWithDocs();
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const created = await api(root, 'POST', '/api/spaces', { name: uniqueName('Cuota'), ownerUserId: user.id, quotaBytes: 3 * KB * KB });
    const space = (await created.json()) as { rootNodeId: string };
    const docs = await createFolder(user.token, space.rootNodeId, 'Docs');
    await history(user.token, docs, [2 * KB * KB, 512 * KB]);
    await login(page, user.userName, userPassword);
    await openVersions(page, docs);

    await versions(page).nth(1).getByTestId('version-restore').click();
    await expect(panel(page).getByRole('alert')).toContainText('No hay espacio en el Espacio');
    // 3 MB of quota, 2.5 MB used and the 2 MB version to restore: 1.5 MB short.
    await expect(panel(page).getByRole('alert')).toContainText('faltan 1,5 MB');
    await expect(versions(page)).toHaveCount(2);
  });

  test('sin «history» no se ofrece y la API lo niega', async ({ page }) => {
    const ana = await userWithDocs();
    const file = await history(ana.token, ana.docs, [KB]);
    const pablo = await createActiveUser('user', 'pablo');
    const pabloToken = await accessTokenFor(pablo.userName, userPassword);
    await setAce(ana.token, ana.docs, pablo.id, { allow: ['read'] });
    await login(page, pablo.userName, userPassword);
    await page.goto(`/files/${ana.docs}`);

    await main(page).getByRole('button', { name: 'Acciones de notas.txt', exact: true }).click();
    await expect(page.getByRole('menuitem', { name: 'Descargar', exact: true })).toBeVisible();
    await expect(page.getByRole('menuitem', { name: 'Versiones', exact: true })).toHaveCount(0);

    const denied = await api(pabloToken, 'GET', `/api/nodes/${file}/versions`);
    expect(denied.status).toBe(403);
    expect(((await denied.json()) as { code: string }).code).toBe('node_action_denied');
  });
});
