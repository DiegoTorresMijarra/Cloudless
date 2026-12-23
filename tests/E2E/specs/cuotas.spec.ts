import type { Page } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { assignSpaceToAdmin, assignUserToAdmin, createSpace, uniqueName } from '../support/authorization';
import { expect, test } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { createJob, jobBody, setUp } from '../support/jobs';
import { api, createFolder } from '../support/nodes';
import { login } from '../support/pages';
import { uploadingRun } from '../support/runs';

const GB = 1024 ** 3;

const main = (page: Page) => page.getByRole('main');
const rows = (page: Page) => page.getByTestId('quota-row');
const spaceRow = (page: Page, name: string) => rows(page).filter({ has: page.getByRole('heading', { name, exact: true }) });
/** The heading of a user carries the user name, which is unique. */
const userRow = (page: Page, userName: string) => rows(page).filter({ hasText: `(${userName})` });
const reservations = (page: Page) => page.getByTestId('reservations');
const rootToken = () => accessTokenFor(superadmin.userName, superadmin.password);

async function openQuotas(page: Page): Promise<void> {
  await page.goto('/admin/quotas');
  await expect(main(page).getByRole('heading', { name: 'Cuotas', exact: true, level: 1 })).toBeVisible();
}

async function openUsers(page: Page): Promise<void> {
  await page.getByRole('tab', { name: 'Usuarios', exact: true }).click();
  await expect(page.getByRole('tab', { name: 'Usuarios', exact: true })).toHaveAttribute('aria-selected', 'true');
}

async function expectNoA11yViolationsInBothThemes(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

const problemCode = async (response: Response) => ({ status: response.status, code: ((await response.json()) as { code: string }).code });

test.describe('cuotas (0165)', () => {
  test('el superadmin pone 20 GB a una persona y la fila muestra la cuota y el porcentaje @mobile', async ({ page }) => {
    const pablo = await createActiveUser('user', 'pablo');
    await login(page, superadmin.userName, superadmin.password);
    await openQuotas(page);
    await openUsers(page);
    const row = userRow(page, pablo.userName);
    await expect(row).toContainText('Cuota: sin límite');

    await row.getByRole('button', { name: 'Cambiar la cuota', exact: true }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByRole('textbox', { name: 'Cuota', exact: true }).fill('20');
    await expectNoA11yViolationsInBothThemes(page, 'editar cuota');
    await dialog.getByRole('button', { name: 'Guardar la cuota', exact: true }).click();

    await expect(dialog).toBeHidden();
    await expect(row).toContainText('Cuota: 20 GB');
    await expect(row).toContainText('0 % usado');
    await expect(row.getByRole('progressbar', { name: `${pablo.userName}): 0 % de la cuota usado` })).toBeVisible();
    await expect(row.getByRole('button', { name: 'Cambiar la cuota', exact: true })).toBeFocused();
    await expectNoA11yViolationsInBothThemes(page, 'cuotas de usuarios');
    await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);
  });

  test('el superadmin ve lo reservado por una Ejecución, la cancela y queda auditado @mobile', async ({ page }) => {
    const root = await rootToken();
    const lucia = await setUp('windows', uniqueName('Pixel'));
    const space = await createSpace(root, uniqueName('Fotos familia'), lucia.user.id);
    const target = await createFolder(lucia.bearer, space.rootNodeId, 'Copias');
    const jobId = await createJob(lucia.bearer, jobBody(lucia.deviceId, target));
    const runId = await uploadingRun(lucia, jobId, ['video.mp4'], 3 * GB);

    await login(page, superadmin.userName, superadmin.password);
    await openQuotas(page);
    const row = spaceRow(page, space.name);
    await expect(row).toContainText('Reservado: 3 GB');
    const section = reservations(page);
    await section.getByRole('combobox', { name: 'Espacio', exact: true }).selectOption({ label: space.name });
    const items = section.getByTestId('reservation');
    await expect(items).toHaveCount(1);
    await expect(section).toContainText('Total retenido: 3 GB');
    await expectNoA11yViolationsInBothThemes(page, 'Ejecuciones que retienen cuota');

    await items.getByRole('button', { name: 'Cancelar Ejecución', exact: true }).click();
    const dialog = page.getByRole('alertdialog');
    await expect(dialog).toContainText('El agente puede abrir otra Ejecución y volver a reservar');
    await expect(dialog.getByRole('link', { name: 'Ajustar la cuota del Espacio', exact: true })).toHaveAttribute('href', `/admin/spaces/${space.id}`);
    await expect(dialog.getByRole('link', { name: 'Revocar el Dispositivo', exact: true })).toHaveAttribute('href', `/admin/users/${lucia.user.id}/devices`);
    await expectNoA11yViolationsInBothThemes(page, 'cancelar Ejecución');
    await dialog.getByRole('button', { name: 'Cancelar Ejecución', exact: true }).click();

    await expect(section).toContainText('Ninguna Ejecución retiene cuota');
    await expect(items).toHaveCount(0);
    await expect(row).toContainText('Reservado: 0 B');
    await expect(section.getByRole('heading', { name: 'Ejecuciones que retienen cuota', exact: true })).toBeFocused();

    const audit = await api(root, 'GET', `/api/admin/audit?action=backup.run.cancelled_by_superadmin&spaceId=${space.id}`);
    const { items: entries } = (await audit.json()) as { items: { details: { data: { runId: string } } }[] };
    expect(entries.map((entry) => entry.details.data.runId)).toEqual([runId]);
  });

  test.describe('cuota no válida', () => {
    test.use({ serviceWorkers: 'block' });

    test('-1 se rechaza en el formulario y, forzado, el servidor responde invalid_quota', async ({ page }) => {
      const root = await rootToken();
      const lucia = await createActiveUser('user', 'lucia');
      const space = await createSpace(root, uniqueName('Cuota mala'), lucia.id);
      const sent: string[] = [];
      // The form never sends a negative number: the request is rewritten to get the answer of the real server.
      await page.route(`**/api/spaces/${space.id}/quota`, async (route) => {
        sent.push(route.request().postData() ?? '');
        await route.continue({ postData: JSON.stringify({ quotaBytes: -1 }) });
      });
      await login(page, superadmin.userName, superadmin.password);
      await openQuotas(page);
      await spaceRow(page, space.name).getByRole('button', { name: 'Cambiar la cuota', exact: true }).click();
      const dialog = page.getByRole('dialog');
      const input = dialog.getByRole('textbox', { name: 'Cuota', exact: true });
      const save = dialog.getByRole('button', { name: 'Guardar la cuota', exact: true });

      await input.fill('-1');
      await save.click();
      await expect(dialog.getByRole('alert')).toContainText('La cuota no es válida');
      expect(sent).toEqual([]);

      await input.fill('5');
      const answer = page.waitForResponse((response) => response.url().endsWith(`/api/spaces/${space.id}/quota`));
      await save.click();
      expect((await answer).status()).toBe(400);
      await expect(dialog.getByRole('alert')).toContainText('La cuota no es válida');
      await expect(dialog).toBeVisible();
    });
  });

  test('una admin cambia cuotas de lo asignado y no ve las Ejecuciones ni a quien no gestiona', async ({ page }) => {
    const root = await rootToken();
    const marta = await createActiveUser('admin', 'marta');
    const pablo = await createActiveUser('user', 'pablo');
    const ana = await createActiveUser('user', 'ana');
    const space = await createSpace(root, uniqueName('Fotos familia'), pablo.id);
    await assignSpaceToAdmin(root, marta.id, space.id);
    await assignUserToAdmin(root, marta.id, pablo.id);
    const token = await accessTokenFor(marta.userName, userPassword);
    expect(await problemCode(await api(token, 'GET', '/api/admin/backup/active-reservations'))).toEqual({ status: 403, code: 'superadmin_required' });
    expect(await problemCode(await api(token, 'PUT', `/api/admin/users/${ana.id}/quota`, { quotaBytes: GB }))).toEqual({
      status: 403,
      code: 'user_not_manageable',
    });
    const asked: string[] = [];
    page.on('request', (request) => {
      if (request.url().includes('/active-reservations')) asked.push(request.url());
    });

    await login(page, marta.userName, userPassword);
    await openQuotas(page);
    const row = spaceRow(page, space.name);
    await row.getByRole('button', { name: 'Cambiar la cuota', exact: true }).click();
    await page.getByRole('dialog').getByRole('textbox', { name: 'Cuota', exact: true }).fill('10');
    await page.getByRole('dialog').getByRole('button', { name: 'Guardar la cuota', exact: true }).click();
    await expect(row).toContainText('Cuota: 10 GB');
    await expect(row.getByRole('progressbar', { name: `${space.name}: 0 % de la cuota usado`, exact: true })).toBeVisible();
    await expect(reservations(page)).toHaveCount(0);
    await expectNoA11yViolationsInBothThemes(page, 'cuotas de una admin');

    await openUsers(page);
    await expect(userRow(page, pablo.userName)).toContainText('Cuota: sin límite');
    await expect(userRow(page, ana.userName)).toHaveCount(0);
    await expect(reservations(page)).toHaveCount(0);
    expect(asked).toEqual([]);
  });
});
