import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { expectNoA11yViolations } from '../support/axe';
import { pwaUrl } from '../support/config';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api } from '../support/nodes';
import { login } from '../support/pages';

// Issue 0167: business settings. The settings are global: only one project writes (no @mobile on those tests), they run
// in series and the edited key is put back at the end, also when a test fails.
const trashKey = 'Storage:DefaultTrashDays';
const main = (page: Page) => page.getByRole('main');
const row = (page: Page, key: string) => main(page).locator(`[data-testid="setting-row"][data-key="${key}"]`);

interface ListedSetting {
  key: string;
  value: unknown;
  source: string;
  version: number;
}

async function listed(token: string, key: string): Promise<ListedSetting> {
  const response = await api(token, 'GET', '/api/admin/settings');
  return ((await response.json()) as ListedSetting[]).find((setting) => setting.key === key)!;
}

/** Writes a setting through the API, as a second superadmin with the screen open would. */
async function write(token: string, key: string, change: { value: number } | 'reset'): Promise<void> {
  const { version } = await listed(token, key);
  const response = await fetch(`${pwaUrl}/api/admin/settings/${encodeURIComponent(key)}${change === 'reset' ? '/reset' : ''}`, {
    method: change === 'reset' ? 'POST' : 'PUT',
    headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json', 'if-match': `"${version}"` },
    body: change === 'reset' ? undefined : JSON.stringify(change),
  });
  expect(response.status).toBe(200);
}

async function openSettings(page: Page): Promise<void> {
  await login(page, superadmin.userName, superadmin.password);
  await expect(page).toHaveURL(/\/files$/);
  await page.goto('/admin/settings');
  await expect(row(page, trashKey)).toBeVisible();
}

test.describe('Ajustes de negocio', () => {
  test.describe.configure({ mode: 'serial' });

  let token: string;
  test.beforeAll(async () => {
    token = await accessTokenFor(superadmin.userName, superadmin.password);
  });
  test.afterEach(async () => {
    const { value, source } = await listed(token, trashKey);
    if (source === 'Edited' || value !== 30) await write(token, trashKey, 'reset');
  });

  test('editar un valor, ver su origen y volver al valor del entorno', async ({ page }) => {
    await openSettings(page);
    const trash = row(page, trashKey);
    await expect(trash.getByRole('heading', { level: 3 })).toHaveText('Días de papelera');
    await expect(trash.getByTestId('setting-value')).toHaveText('30');
    await expect(trash.getByTestId('setting-origin')).toHaveText('Valor del entorno');

    await trash.getByRole('button', { name: 'Editar' }).click();
    const field = trash.getByLabel('Días de papelera', { exact: true });
    await expect(field).toBeFocused();
    await field.fill('14');
    await trash.getByRole('button', { name: 'Guardar', exact: true }).click();

    await expect(trash.getByTestId('setting-value')).toHaveText('14');
    await expect(trash.getByTestId('setting-origin')).toContainText(new RegExp(`editado por ${superadmin.userName} el `, 'i'));
    await expect(trash.getByTestId('setting-env-warning')).toContainText('La configuración del servidor dice 30');
    await expect(trash.getByRole('button', { name: 'Editar' })).toBeFocused();

    await trash.getByRole('button', { name: 'Volver al valor del entorno' }).click();
    const dialog = page.getByRole('alertdialog');
    await expect(dialog).toContainText('30');
    await dialog.getByRole('button', { name: 'Volver al valor del entorno' }).click();

    await expect(trash.getByTestId('setting-value')).toHaveText('30');
    await expect(trash.getByTestId('setting-origin')).toHaveText('Valor del entorno');
    await expect(trash.getByTestId('setting-env-warning')).toHaveCount(0);
  });

  test('error: una regla entre ajustes no cambia nada', async ({ page }) => {
    // The range of MaxPatchBytes ends at 512 MB, so the rule is broken from the other side: a file limit below the chunk size.
    const key = 'Ingest:MaxFileBytes';
    const before = await listed(token, key);
    await openSettings(page);
    const file = row(page, key);
    await file.getByRole('button', { name: 'Editar' }).click();
    await file.getByRole('textbox').fill('32');
    await file.getByLabel('Unidad', { exact: true }).selectOption('MB');
    await file.getByRole('button', { name: 'Guardar', exact: true }).click();

    await expect(file.getByTestId('setting-error')).toContainText('El tamaño de trozo no puede superar el tamaño máximo de fichero');
    await expect(file.getByRole('textbox')).toHaveValue('32');
    expect(await listed(token, key)).toEqual(before);
  });

  test('error: otro superadmin cambió el valor', async ({ page }) => {
    await openSettings(page);
    const trash = row(page, trashKey);
    await trash.getByRole('button', { name: 'Editar' }).click();
    const field = trash.getByLabel('Días de papelera', { exact: true });
    await field.fill('14');
    await write(token, trashKey, { value: 7 });
    await trash.getByRole('button', { name: 'Guardar', exact: true }).click();

    await expect(trash.getByTestId('setting-error')).toContainText('Otra persona lo cambió; revisa los datos');
    await expect(trash.getByTestId('setting-error')).toContainText('Valor actual: 7');
    await expect(field).toHaveValue('14');

    await trash.getByRole('button', { name: 'Guardar', exact: true }).click();
    await expect(trash.getByTestId('setting-value')).toHaveText('14');
  });
});

test.describe('Ajustes: acceso y accesibilidad @mobile', () => {
  test('un admin vuelve a /files con el aviso y la API responde 403', async ({ page }) => {
    const marta = await createActiveUser('admin', 'marta');
    await login(page, marta.userName, userPassword);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Archivos');
    await page.goto('/admin/settings');
    await expect(page).toHaveURL(/\/files$/);
    await expect(page.locator('dc-notice').getByText('No tienes permiso para ver esta página')).toBeVisible();

    const response = await api(await accessTokenFor(marta.userName, userPassword), 'GET', '/api/admin/settings');
    expect(response.status).toBe(403);
    expect(await response.json()).toMatchObject({ code: 'superadmin_required' });
  });

  test('cada control tiene etiqueta, se recorre con el teclado y axe no encuentra infracciones', async ({ page }) => {
    await openSettings(page);
    const trash = row(page, trashKey);
    await trash.getByRole('button', { name: 'Editar' }).focus();
    await page.keyboard.press('Enter');
    await expect(trash.getByLabel('Días de papelera', { exact: true })).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(trash.getByRole('button', { name: 'Guardar', exact: true })).toBeFocused();

    const versioning = row(page, 'Storage:DefaultVersioning');
    await versioning.getByRole('button', { name: 'Editar' }).click();
    await expect(versioning.getByRole('switch', { name: 'Conservar Versiones' })).toBeFocused();

    for (const control of await main(page).locator('input, select').all()) {
      await expect(control).toHaveAccessibleName(/.+/);
    }
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme });
      await expectNoA11yViolations(page, `ajustes (${colorScheme})`);
    }
  });
});
