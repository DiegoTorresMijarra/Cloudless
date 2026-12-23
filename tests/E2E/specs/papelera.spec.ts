import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { expectNoA11yViolations } from '../support/axe';
import { accessTokenFor, createActiveUser, userPassword } from '../support/identity';
import { api, childId, createFolder, setAce } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';
import { uploadFiles } from '../support/uploads';

// Issue 0161: the trash of a Space.
const main = (page: Page) => page.getByRole('main');
const rows = (page: Page) => main(page).getByTestId('trash-row');
const row = (page: Page, name: string) => rows(page).filter({ hasText: name });
const menu = (page: Page, name: string) => main(page).getByRole('button', { name: `Acciones de ${name}`, exact: true });

async function userWithRoot() {
  const user = await createActiveUser('user', 'tere');
  const token = await accessTokenFor(user.userName, userPassword);
  return { ...user, token, root: await personalRootNodeId(user.userName) };
}

async function trash(token: string, nodeId: string): Promise<void> {
  expect((await api(token, 'DELETE', `/api/nodes/${nodeId}`)).status).toBe(200);
}

async function choose(page: Page, name: string, action: string): Promise<void> {
  await menu(page, name).click();
  await page.getByRole('menuitem', { name: action, exact: true }).click();
}

async function axeInBothThemes(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

test.describe('Papelera @mobile', () => {
  test('desde la raíz: restaurar con otro nombre, primero la carpeta de origen, y vaciar', async ({ page }) => {
    test.setTimeout(120_000);
    const user = await userWithRoot();
    const content = Buffer.from('hola');
    await uploadFiles(user.token, user.root, [{ path: 'a.txt', content }]);
    await trash(user.token, await childId(user.token, user.root, 'a.txt'));
    await uploadFiles(user.token, user.root, [{ path: 'a.txt', content }]);
    const viajes = await createFolder(user.token, user.root, 'Viajes');
    const year = await createFolder(user.token, viajes, '2024');
    await trash(user.token, year);
    await trash(user.token, viajes);

    await login(page, user.userName, userPassword);
    await page.goto(`/files/${user.root}`);
    await main(page).getByRole('link', { name: 'Papelera', exact: true }).click();
    await expect(page).toHaveURL(`/files/${user.root}/trash`);
    await expect(rows(page)).toHaveCount(3);
    await expect(row(page, '2024')).toContainText('/Viajes/2024');
    await expect(row(page, 'a.txt')).toContainText('4 B');
    await expect(row(page, 'a.txt')).toContainText('Caduca');
    await axeInBothThemes(page, 'papelera');

    await choose(page, '2024', 'Restaurar');
    await expect(main(page).getByTestId('trash-error')).toContainText('«Viajes» está en la papelera. Restáurala primero');
    await expect(rows(page)).toHaveCount(3);

    await menu(page, 'a.txt').focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('menuitem', { name: 'Restaurar', exact: true })).toBeFocused();
    // The permissions of the entry arrive after the menu opens.
    await expect(page.getByRole('menuitem', { name: 'Restaurar', exact: true })).not.toHaveAttribute('aria-disabled', 'true');
    await page.keyboard.press('Enter');
    const dialog = page.getByRole('dialog');
    const field = dialog.getByRole('textbox');
    await expect(field).toHaveValue('a (restaurado).txt');
    await axeInBothThemes(page, 'restaurar con otro nombre');
    await field.fill('a.txt');
    await field.press('Enter');
    await expect(dialog).toContainText('Ya existe un elemento con ese nombre');
    await field.fill('a (restaurado).txt');
    await field.press('Enter');
    await expect(dialog).toHaveCount(0);
    await expect(rows(page)).toHaveCount(2);
    await expect(row(page, 'a.txt')).toHaveCount(0);
    await expect.poll(() => page.evaluate(() => document.activeElement !== document.body)).toBe(true);

    await main(page).getByRole('button', { name: 'Vaciar papelera', exact: true }).click();
    await expect(page.getByRole('alertdialog')).toContainText('2 elementos');
    await page.getByRole('alertdialog').getByRole('button', { name: 'Vaciar papelera', exact: true }).click();
    await expect(main(page)).toContainText('La papelera está vacía');
    await expect(rows(page)).toHaveCount(0);
  });

  test('eliminar definitivamente, y avisar de lo que otra sesión ya restauró', async ({ page }) => {
    const user = await userWithRoot();
    const one = await createFolder(user.token, user.root, 'Uno');
    const two = await createFolder(user.token, user.root, 'Dos');
    await trash(user.token, one);
    await trash(user.token, two);
    await login(page, user.userName, userPassword);
    await page.goto(`/files/${user.root}/trash`);
    await expect(rows(page)).toHaveCount(2);

    await choose(page, 'Uno', 'Eliminar definitivamente');
    await page.getByRole('alertdialog').getByRole('button', { name: 'Eliminar definitivamente', exact: true }).click();
    await expect(rows(page)).toHaveCount(1);

    expect((await api(user.token, 'POST', `/api/trash/${two}/restore`, {})).status).toBeLessThan(300);
    await choose(page, 'Dos', 'Restaurar');
    await expect(main(page).getByTestId('trash-error')).toBeVisible();
    await expect(main(page)).toContainText('La papelera está vacía');
  });

  test('sin «admin» sobre la raíz no se ofrece vaciar y la API lo niega', async ({ page }) => {
    const ana = await userWithRoot();
    const old = await createFolder(ana.token, ana.root, 'Vieja');
    const pablo = await createActiveUser('user', 'pablo');
    const pabloToken = await accessTokenFor(pablo.userName, userPassword);
    await setAce(ana.token, ana.root, pablo.id, { allow: ['read', 'delete'] });
    await trash(ana.token, old);
    await login(page, pablo.userName, userPassword);
    await page.goto(`/files/${ana.root}/trash`);

    await expect(rows(page)).toHaveCount(1);
    await expect(main(page).getByRole('button', { name: 'Vaciar papelera', exact: true })).toHaveCount(0);

    const me = (await (await api(ana.token, 'GET', `/api/nodes/${ana.root}`)).json()) as { spaceId: string };
    const denied = await api(pabloToken, 'POST', `/api/spaces/${me.spaceId}/trash/empty`, { confirm: true });
    expect(denied.status).toBe(403);
  });
});
