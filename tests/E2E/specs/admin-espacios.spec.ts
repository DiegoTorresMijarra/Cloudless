import type { Page } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { assignSpaceToAdmin, assignUserToAdmin, createSpace, uniqueName } from '../support/authorization';
import { pwaUrl } from '../support/config';
import { expect, test } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api } from '../support/nodes';
import { login } from '../support/pages';

const main = (page: Page) => page.getByRole('main');
const rows = (page: Page) => page.getByTestId('space-row');
const row = (page: Page, name: string) => rows(page).filter({ has: page.getByRole('link', { name, exact: true }) });
const button = (page: Page, name: string) => page.getByRole('button', { name, exact: true });
const owner = (page: Page) => page.getByTestId('space-owner');
const rootToken = () => accessTokenFor(superadmin.userName, superadmin.password);
const option = (user: { displayName: string; userName: string }) => ({ label: `${user.displayName} (${user.userName})` });

async function openSpaces(page: Page): Promise<void> {
  await page.goto('/admin/spaces');
  await expect(main(page).getByRole('heading', { name: 'Espacios', exact: true, level: 1 })).toBeVisible();
}

async function openSpace(page: Page, id: string, name: string): Promise<void> {
  await page.goto(`/admin/spaces/${id}`);
  await expect(main(page).getByRole('heading', { name, exact: true, level: 1 })).toBeVisible();
}

const expectNoHorizontalScroll = (page: Page) =>
  expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);

test.describe('administrar Espacios (0163)', () => {
  test('el superadmin crea un Espacio compartido y su propietaria lo ve', async ({ page, browser }) => {
    const lucia = await createActiveUser('user', 'lucia');
    const name = uniqueName('Fotos familia');
    await login(page, superadmin.userName, superadmin.password);
    await openSpaces(page);

    await page.getByRole('textbox', { name: 'Nombre', exact: true }).fill(name);
    await page.getByRole('combobox', { name: 'Propietario', exact: true }).selectOption(option(lucia));
    await page.getByRole('textbox', { name: 'Cuota', exact: true }).fill('50');
    await button(page, 'Crear Espacio').click();

    await expect(row(page, name)).toContainText('0 B de 50 GB');
    await expect(row(page, name)).toContainText(lucia.displayName);

    const context = await browser.newContext();
    const other = await context.newPage();
    await login(other, lucia.userName, userPassword);
    await other.goto('/files');
    await expect(main(other)).toContainText(name);
    await context.close();
  });

  test('eliminar exige escribir el nombre; queda «Eliminándose» y desaparece @mobile', async ({ page }) => {
    const root = await rootToken();
    const lucia = await createActiveUser('user', 'lucia');
    const name = uniqueName('Pruebas');
    const space = await createSpace(root, name, lucia.id);
    await login(page, superadmin.userName, superadmin.password);
    await openSpace(page, space.id, name);
    // A long owner name must not make the page wider than the screen.
    await expect(main(page).getByTestId('space-owner')).toContainText(lucia.displayName);
    await expectNoHorizontalScroll(page);

    await button(page, 'Eliminar el Espacio…').click();
    const dialog = page.getByRole('dialog', { name: `Eliminar ${name}`, exact: true });
    const input = dialog.getByRole('textbox', { name: 'Escribe el nombre del Espacio para confirmar', exact: true });
    const confirm = dialog.getByRole('button', { name: 'Eliminar', exact: true });
    await input.fill(name.slice(0, -1));
    await expect(confirm).toBeDisabled();
    await input.fill(name);
    await expectNoA11yViolations(page, 'eliminar Espacio');
    await confirm.click();

    await expect(dialog).toBeHidden();
    await expect(main(page)).toContainText('Eliminándose');
    await api(root, 'POST', '/api/admin/storage/maintenance/space-deletion');
    await expect(main(page)).toContainText('El Espacio se ha eliminado', { timeout: 30_000 });
    await expect(main(page).getByRole('link', { name: 'Volver a Espacios', exact: true })).toBeFocused();

    await openSpaces(page);
    await expect(rows(page).first()).toBeVisible();
    await expect(row(page, name)).toHaveCount(0);
    await expectNoHorizontalScroll(page);
  });

  test('el segundo cambio de propietario avisa de que ha cambiado y recarga', async ({ page, context }) => {
    const root = await rootToken();
    const first = await createActiveUser('user', 'pablo');
    const lucia = await createActiveUser('user', 'lucia');
    const ana = await createActiveUser('user', 'ana');
    const name = uniqueName('Fotos familia');
    const space = await createSpace(root, name, first.id);
    await login(page, superadmin.userName, superadmin.password);
    await openSpace(page, space.id, name);
    const second = await context.newPage();
    await openSpace(second, space.id, name);

    await page.getByRole('combobox', { name: 'Propietario', exact: true }).selectOption(option(lucia));
    await button(page, 'Cambiar el propietario').click();
    await expect(owner(page)).toContainText(lucia.displayName);

    await second.getByRole('combobox', { name: 'Propietario', exact: true }).selectOption(option(ana));
    await button(second, 'Cambiar el propietario').click();
    await expect(second.getByRole('alert')).toContainText('El propietario del Espacio ha cambiado mientras tanto');
    await expect(owner(second)).toContainText(lucia.displayName);
  });

  test('un admin no puede nombrarse propietario y solo ve lo que le toca', async ({ page }) => {
    const root = await rootToken();
    const marta = await createActiveUser('admin', 'marta');
    const pablo = await createActiveUser('user', 'pablo');
    const stranger = await createActiveUser('user', 'lucia');
    const trips = uniqueName('Viajes Pablo');
    const space = await createSpace(root, trips, pablo.id);
    const other = uniqueName('Ajeno');
    await createSpace(root, other, stranger.id);
    await assignUserToAdmin(root, marta.id, pablo.id);
    await assignSpaceToAdmin(root, marta.id, space.id);
    await login(page, marta.userName, userPassword);

    await openSpaces(page);
    await expect(row(page, trips)).toHaveCount(1);
    await expect(row(page, other)).toHaveCount(0);

    await openSpace(page, space.id, trips);
    await page.getByRole('combobox', { name: 'Propietario', exact: true }).selectOption(option(marta));
    await button(page, 'Cambiar el propietario').click();
    await expect(page.getByRole('alert')).toContainText('No puedes nombrarte propietario');
    await expect(owner(page)).toContainText(pablo.displayName);
    await expect(button(page, 'Cambiar el propietario')).toBeFocused();
  });

  test('reasignar los Espacios de una cuenta desactivada desde su ficha', async ({ page }) => {
    const root = await rootToken();
    const ana = await createActiveUser('user', 'ana');
    const lucia = await createActiveUser('user', 'lucia');
    const name = uniqueName('Recetas');
    await createSpace(root, name, ana.id);
    const deactivated = await fetch(`${pwaUrl}/api/admin/users/${ana.id}/deactivate`, { method: 'POST', headers: { authorization: `Bearer ${root}` } });
    expect(deactivated.status).toBe(204);
    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`/admin/users/${ana.id}`);

    await expect(page.getByTestId('reassign-space')).toHaveCount(2);
    await page.getByRole('combobox', { name: 'Nuevo propietario', exact: true }).selectOption(option(lucia));
    await button(page, 'Reasignar Espacios').click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Reasignar', exact: true }).click();
    await expect(main(page)).toContainText(`Espacios reasignados a ${lucia.displayName}: 2`);

    await openSpaces(page);
    await page.getByRole('combobox', { name: 'Filtrar por propietario', exact: true }).selectOption(option(lucia));
    // Her personal Space and the two of ana, one of them ana's former personal Space.
    await expect(rows(page)).toHaveCount(3);
    await expect(row(page, name)).toContainText(lucia.displayName);
  });

  test('accesible y usable con teclado, en claro y oscuro @mobile', async ({ page }) => {
    const root = await rootToken();
    const lucia = await createActiveUser('user', 'lucia');
    const name = uniqueName('Teclado');
    const space = await createSpace(root, name, lucia.id);
    const created = uniqueName('Nuevo');
    await login(page, superadmin.userName, superadmin.password);
    await openSpaces(page);
    await expect(row(page, name)).toHaveCount(1);
    await expectNoA11yViolations(page, '/admin/spaces (claro)');

    await page.getByRole('textbox', { name: 'Nombre', exact: true }).focus();
    await page.keyboard.type(created);
    await page.keyboard.press('Tab');
    await expect(page.getByRole('combobox', { name: 'Propietario', exact: true })).toBeFocused();
    await page.getByRole('combobox', { name: 'Propietario', exact: true }).selectOption(option(lucia));
    await page.keyboard.press('Tab');
    await expect(page.getByRole('textbox', { name: 'Cuota', exact: true })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(row(page, created)).toContainText('sin límite');

    await page.emulateMedia({ colorScheme: 'dark' });
    await expectNoA11yViolations(page, '/admin/spaces (oscuro)');
    await openSpace(page, space.id, name);
    await expectNoA11yViolations(page, 'Espacio (oscuro)');
    await page.emulateMedia({ colorScheme: 'light' });
    await expectNoA11yViolations(page, 'Espacio (claro)');
  });
});
