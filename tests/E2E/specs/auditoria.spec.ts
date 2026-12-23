import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { assignUserToAdmin, statusOf } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { pwaUrl } from '../support/config';
import { accessTokenFor, createActiveUser, superadmin, userPassword, type Role } from '../support/identity';
import { api, createFolder } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';

// Issue 0166: audit viewer at /admin/audit. The log is append only, so each test narrows the query to its own data.
const rows = (page: Page) => page.getByTestId('audit-row');
const rowActions = (page: Page) => page.getByTestId('audit-row-action');
const rowPrincipals = (page: Page) => page.getByTestId('audit-row-principal');
const status = (page: Page) => page.getByTestId('audit-status');

/** A user with a token: logging in to get it writes `identity.login.succeeded`. */
async function person(role: Role, prefix: string) {
  const user = await createActiveUser(role, prefix);
  return { ...user, token: await accessTokenFor(user.userName, userPassword) };
}

const superToken = () => accessTokenFor(superadmin.userName, superadmin.password);

async function openAudit(page: Page, userName: string, password: string, query = ''): Promise<void> {
  await login(page, userName, password);
  await page.goto(`/admin/audit${query}`);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Auditoría');
}

test.describe('Auditoría', () => {
  test('el superadmin filtra por prefijo de acción y ve lo más reciente primero @mobile', async ({ page }) => {
    const pablo = await person('user', 'pablo');
    const root = await personalRootNodeId(pablo.userName);
    const from = await createFolder(pablo.token, root, 'Origen');
    const to = await createFolder(pablo.token, root, 'Destino');
    expect((await api(pablo.token, 'PATCH', `/api/nodes/${from}`, { parentId: to })).status).toBe(204);

    await openAudit(page, superadmin.userName, superadmin.password, `?principalId=${pablo.id}`);
    await page.getByLabel('Acción', { exact: true }).fill('storage.*');
    await page.getByRole('button', { name: 'Filtrar', exact: true }).click();

    await expect(page).toHaveURL(new RegExp(`/admin/audit\\?action=storage\\.\\*&principalId=${pablo.id}$`));
    await expect(rowActions(page).first()).toHaveText('storage.node.moved');
    for (const action of await rowActions(page).all()) await expect(action).toHaveText(/^storage\./);
    const times = await rows(page).locator('time').evaluateAll((all) => all.map((t) => t.getAttribute('datetime')!));
    expect(times.length).toBeGreaterThan(1);
    expect(times).toEqual([...times].sort((a, b) => Date.parse(b) - Date.parse(a)));
  });

  test('los detalles de una entrada se muestran como texto literal', async ({ page, consoleErrors }) => {
    const name = '<img src=x onerror=alert(1)>';
    const pablo = await person('user', 'pablo');
    const folder = await createFolder(pablo.token, await personalRootNodeId(pablo.userName), name);
    const alerts: string[] = [];
    page.on('dialog', (dialog) => {
      alerts.push(dialog.message());
      void dialog.dismiss();
    });

    await openAudit(page, superadmin.userName, superadmin.password, `?action=storage.node.created&nodeId=${folder}`);
    await expect(rows(page)).toHaveCount(1);
    await rows(page).first().click();

    const dialog = page.getByRole('dialog');
    await expect(dialog.getByText(name, { exact: true })).toBeVisible();
    await expect(dialog.locator('img')).toHaveCount(0);
    expect(alerts).toEqual([]);
    expect(consoleErrors).toEqual([]);
  });

  test('un rango de 5 años se explica junto a los filtros', async ({ page }) => {
    await openAudit(page, superadmin.userName, superadmin.password);
    await page.getByLabel('Desde').fill('2021-01-01');
    await page.getByLabel('Hasta').fill('2026-01-01');
    await page.getByRole('button', { name: 'Filtrar', exact: true }).click();

    await expect(page.locator('form').getByRole('alert')).toContainText('366 días');
    await expect(page.getByRole('button', { name: 'Reintentar' })).toHaveCount(0);
    await expectNoA11yViolations(page, 'auditoría con filtros no válidos');
  });

  test('un admin solo ve las entradas de su alcance', async ({ page }) => {
    const marta = await person('admin', 'marta');
    const pablo = await person('user', 'pablo');
    const ana = await person('user', 'ana');
    await assignUserToAdmin(await superToken(), marta.id, pablo.id);

    await openAudit(page, marta.userName, userPassword, '?action=identity.login.succeeded');

    await expect(rowPrincipals(page).filter({ hasText: pablo.userName }).first()).toBeVisible();
    await expect(status(page)).toHaveText(/^\d+ entradas?$/);
    await expect(rowPrincipals(page).filter({ hasText: ana.userName })).toHaveCount(0);
    await expect(page.getByLabel('Cuenta creada por')).toHaveCount(0);
  });

  test('un user vuelve a /files con el aviso y la API responde 403', async ({ page }) => {
    const pablo = await person('user', 'pablo');
    await login(page, pablo.userName, userPassword);
    await page.goto('/admin/audit');

    await expect(page).toHaveURL(/\/files$/);
    await expect(page.locator('dc-notice').getByText('No tienes permiso para ver esta página')).toBeVisible();
    expect(await statusOf(pablo.token, '/api/admin/audit')).toBe(403);
  });

  test('desde la ficha de un admin, sus acciones sobre los usuarios que creó', async ({ page }) => {
    const marta = await person('admin', 'marta');
    const userName = `creado-${marta.userName}`.slice(0, 64);
    const created = await api(marta.token, 'POST', '/api/admin/users', { userName, displayName: 'Creado por Marta', role: 'user' });
    expect(created.status).toBe(201);

    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`${pwaUrl}/admin/users/${marta.id}`);
    await page.getByRole('link', { name: 'Acciones de este admin sobre usuarios que creó', exact: true }).click();

    await expect(page).toHaveURL(new RegExp(`/admin/audit\\?principalId=${marta.id}&targetCreatedBy=${marta.id}$`));
    await expect(rows(page).first()).toBeVisible();
    for (const principal of await rowPrincipals(page).all()) await expect(principal).toContainText(marta.userName);
    await page.goBack();
    await expect(page).toHaveURL(new RegExp(`/admin/users/${marta.id}$`));
  });

  test('se usa con el teclado y pasa axe en claro y oscuro @mobile', async ({ page }) => {
    const pablo = await person('user', 'pablo');
    await openAudit(page, superadmin.userName, superadmin.password, `?principalId=${pablo.id}`);

    await page.getByLabel('Acción', { exact: true }).fill('identity.login.succeeded');
    await page.keyboard.press('Enter');
    await expect(rowPrincipals(page).first()).toContainText(pablo.userName);
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme });
      await expectNoA11yViolations(page, `auditoría (${colorScheme})`);
    }

    await rows(page).first().focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('dialog')).toBeVisible();
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme });
      await expectNoA11yViolations(page, `detalle de auditoría (${colorScheme})`);
    }
    await page.keyboard.press('Escape');
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await expect(rows(page).first()).toBeFocused();
  });
});
