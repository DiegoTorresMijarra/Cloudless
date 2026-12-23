import type { Page } from '@playwright/test';
import { createSpace, uniqueName } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { pwaUrl } from '../support/config';
import { linkDevice } from '../support/devices';
import { test, expect } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api, createFolder, setAce } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';

// Issue 0169: the Jobs of a Device (/devices/:deviceId/jobs).
const NETWORK_TEXT = 'Las unidades de red no se pueden copiar en esta versión: elige una carpeta de un disco del equipo';

async function setUp(platform: 'windows' | 'linux' = 'windows', deviceName = 'Portátil') {
  const user = await createActiveUser('user', 'e2e-jobs');
  const bearer = await accessTokenFor(user.userName, userPassword);
  const device = await linkDevice(bearer, deviceName, platform);
  const rootId = await personalRootNodeId(user.userName);
  const targetId = await createFolder(bearer, rootId, 'Copias');
  const spaces = (await (await api(bearer, 'GET', '/api/spaces')).json()) as { rootNodeId: string; name: string }[];
  const spaceName = spaces.find((s) => s.rootNodeId === rootId)!.name;
  return { user, bearer, deviceId: device.device_id, targetId, spaceName };
}

const jobBody = (deviceId: string, targetFolderId: string, name = 'Documentos', clientPath = 'C:\\Users\\lucia\\Documentos') => ({
  deviceId,
  name,
  targetFolderId,
  sources: [{ name: 'Docs', clientPath }],
  schedule: { kind: 'interval', intervalMinutes: 60, timeZone: 'Europe/Madrid', wifiOnly: false, chargingOnly: false },
  deleteMode: 'keep',
});

async function createJob(bearer: string, body: unknown): Promise<string> {
  const response = await api(bearer, 'POST', '/api/backup/jobs', body);
  if (response.status !== 201) throw new Error(`POST /api/backup/jobs answered ${response.status}: ${await response.text()}`);
  return ((await response.json()) as { id: string }).id;
}

/** Saves the Job from «another tab»: the same user, through the API, with the first revision. */
async function updateElsewhere(bearer: string, jobId: string, body: unknown): Promise<number> {
  const response = await fetch(`${pwaUrl}/api/backup/jobs/${jobId}`, {
    method: 'PUT',
    headers: { authorization: `Bearer ${bearer}`, 'content-type': 'application/json', 'if-match': '"1"' },
    body: JSON.stringify(body),
  });
  return response.status;
}

/** Signs in and reaches the Jobs of the Device from the Devices screen. */
async function openJobs(page: Page, userName: string): Promise<void> {
  await login(page, userName, userPassword);
  await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Dispositivos' }).click();
  await page.getByTestId('device-row').getByRole('link', { name: 'Copias', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Copias');
}

async function fillJob(page: Page, space: string, source: { name: string; path: string }): Promise<void> {
  await page.getByRole('button', { name: 'Nuevo Job' }).click();
  await page.getByLabel('Nombre del Job').fill('Documentos');
  await page.getByRole('button', { name: 'Elegir carpeta de destino' }).click();
  const dialog = page.getByRole('dialog');
  const folder = (name: string) => dialog.getByTestId('picker-folder').filter({ has: page.getByTestId('picker-name').getByText(name, { exact: true }) });
  await folder(space).click();
  await folder('Copias').click();
  await dialog.getByTestId('picker-confirm').click();
  await expect(dialog).toHaveCount(0);
  await page.getByLabel('Nombre de la carpeta de origen').fill(source.name);
  await page.getByLabel('Ruta en el equipo').fill(source.path);
}

const save = (page: Page) => page.getByRole('button', { name: 'Guardar el Job' }).click();

test.describe('Jobs de un Dispositivo', () => {
  test('crear un Job lo deja activo en la lista @mobile', async ({ page }) => {
    const { user, deviceId, spaceName } = await setUp();
    await openJobs(page, user.userName);
    await expect(page).toHaveURL(new RegExp(`/devices/${deviceId}/jobs$`));
    await fillJob(page, spaceName, { name: 'Docs', path: 'C:\\Users\\lucia\\Documentos' });
    await save(page);
    const row = page.getByTestId('job-row');
    await expect(row).toHaveCount(1);
    await expect(row).toContainText('Activo');
    await expect(row).toContainText('C:\\Users\\lucia\\Documentos');
    await expect(row).toContainText('Cada 60 minutos');
  });

  test('una ruta que no vale para Linux se marca y el servidor también la rechaza', async ({ page }) => {
    const { user, bearer, deviceId, targetId, spaceName } = await setUp('linux', 'Servidor');
    await openJobs(page, user.userName);
    await fillJob(page, spaceName, { name: 'Fotos', path: 'D:\\Fotos' });
    await save(page);
    await expect(page.getByLabel('Ruta en el equipo')).toHaveAttribute('aria-invalid', 'true');
    await expect(page.getByTestId('job-form').getByRole('alert')).toContainText('La ruta no tiene un formato válido');
    const response = await api(bearer, 'POST', '/api/backup/jobs', jobBody(deviceId, targetId, 'Fotos', 'D:\\Fotos'));
    expect(response.status).toBe(400);
    expect(await response.json()).toMatchObject({ code: 'invalid_client_path' });
  });

  test.describe('sin service worker', () => {
    // The service worker would answer the request before `page.route` could see it.
    test.use({ serviceWorkers: 'block' });

    test('una ruta de red se rechaza en el campo, con y sin validación local', async ({ page }) => {
      const { user, spaceName } = await setUp();
      await openJobs(page, user.userName);
      await fillJob(page, spaceName, { name: 'NAS', path: '\\\\nas\\fotos' });
      await save(page);
      const path = page.getByLabel('Ruta en el equipo');
      const alert = page.getByTestId('job-form').getByRole('alert');
      await expect(path).toHaveAttribute('aria-invalid', 'true');
      await expect(path).toBeFocused();
      await expect(alert).toContainText(NETWORK_TEXT);
      await expect(path).toHaveAccessibleDescription(new RegExp(NETWORK_TEXT));

      // The local check is skipped by rewriting the request: the answer of the real server lands on the same field.
      await page.route('**/api/backup/jobs', async (route) => {
        if (route.request().method() !== 'POST') return route.continue();
        const body = route.request().postDataJSON() as { sources: { clientPath: string }[] };
        body.sources[0].clientPath = '\\\\nas\\fotos';
        await route.continue({ postData: JSON.stringify(body) });
      });
      await path.fill('C:\\fotos');
      await expect(path).not.toHaveAttribute('aria-invalid', 'true');
      await save(page);
      await expect(alert).toContainText(NETWORK_TEXT);
      await expect(path).toHaveAttribute('aria-invalid', 'true');
      await expect(path).toHaveValue('C:\\fotos');
    });
  });

  test('la edición concurrente no pisa los cambios ni pierde lo escrito', async ({ page }) => {
    const { user, bearer, deviceId, targetId } = await setUp();
    const jobId = await createJob(bearer, jobBody(deviceId, targetId));
    await openJobs(page, user.userName);
    await page.getByRole('button', { name: 'Editar', exact: true }).click();
    await page.getByLabel('Nombre del Job').fill('Mis documentos');
    const other = await updateElsewhere(bearer, jobId, jobBody(deviceId, targetId, 'Otro nombre'));
    expect(other).toBe(200);
    await save(page);
    await expect(page.getByTestId('job-form')).toContainText('Otra persona lo cambió; revisa los datos');
    await expect(page.getByLabel('Nombre del Job')).toHaveValue('Mis documentos');
    await save(page);
    await expect(page.getByTestId('job-row')).toContainText('Mis documentos');
  });

  test('ejecutar ahora avisa de cuándo lo recogerá el equipo y se puede eliminar', async ({ page }) => {
    const { user, bearer, deviceId, targetId } = await setUp();
    await createJob(bearer, jobBody(deviceId, targetId));
    await openJobs(page, user.userName);
    await page.getByRole('button', { name: 'Ejecutar ahora' }).click();
    await expect(page.getByTestId('job-status')).toContainText('El equipo lo recogerá en su próxima consulta');
    await page.getByRole('button', { name: 'Eliminar', exact: true }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Eliminar el Job' }).click();
    await expect(page.getByTestId('jobs-empty')).toBeVisible();
  });

  test('el superadmin ve los Jobs sin rutas del equipo ni acciones', async ({ page }) => {
    const { user, bearer, deviceId, targetId } = await setUp();
    const jobId = await createJob(bearer, jobBody(deviceId, targetId));
    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`/admin/users/${user.id}/devices`);
    await page.getByTestId('device-row').getByRole('link', { name: 'Copias', exact: true }).click();
    const row = page.getByTestId('job-row');
    await expect(row).toContainText('Documentos');
    await expect(row).not.toContainText('C:\\');
    for (const name of ['Nuevo Job', 'Editar', 'Ejecutar ahora', 'Desactivar', 'Eliminar']) {
      await expect(page.getByRole('button', { name, exact: true })).toHaveCount(0);
    }
    const admin = await accessTokenFor(superadmin.userName, superadmin.password);
    const response = await api(admin, 'PUT', `/api/backup/jobs/${jobId}`, jobBody(deviceId, targetId));
    expect(response.status).toBe(404);
    expect(await response.json()).toMatchObject({ code: 'job_not_found' });
  });

  test('sin write sobre la carpeta de destino no se crea el Job', async ({ page }) => {
    const { user, bearer, deviceId } = await setUp();
    const admin = await accessTokenFor(superadmin.userName, superadmin.password);
    const owner = await createActiveUser('user', 'e2e-duenio');
    const space = await createSpace(admin, uniqueName('Familia'), owner.id);
    const photos = await createFolder(admin, space.rootNodeId, 'Fotos familia');
    await setAce(admin, space.rootNodeId, user.id, { allow: ['read'] });
    await setAce(admin, photos, user.id, { allow: ['read', 'backup.manage'] });
    await openJobs(page, user.userName);
    await page.getByRole('button', { name: 'Nuevo Job' }).click();
    await page.getByLabel('Nombre del Job').fill('Documentos');
    await page.getByRole('button', { name: 'Elegir carpeta de destino' }).click();
    const dialog = page.getByRole('dialog');
    const folder = (name: string) => dialog.getByTestId('picker-folder').filter({ has: page.getByTestId('picker-name').getByText(name, { exact: true }) });
    await folder(space.name).click();
    await folder('Fotos familia').click();
    await dialog.getByTestId('picker-confirm').click();
    await page.getByLabel('Nombre de la carpeta de origen').fill('Docs');
    await page.getByLabel('Ruta en el equipo').fill('C:\\Docs');
    await save(page);
    await expect(page.getByTestId('job-form')).toContainText('No tienes permiso para hacer esto');
    const response = await api(bearer, 'GET', `/api/backup/jobs?deviceId=${deviceId}`);
    expect(await response.json()).toEqual([]);
  });

  test('el formulario se completa con teclado y no tiene infracciones de accesibilidad @mobile', async ({ page }) => {
    const { user, bearer, deviceId, targetId } = await setUp();
    await createJob(bearer, jobBody(deviceId, targetId));
    await openJobs(page, user.userName);
    for (const scheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme: scheme });
      await expectNoA11yViolations(page, `jobs ${scheme}`);
    }
    await page.getByRole('button', { name: 'Editar', exact: true }).focus();
    await page.keyboard.press('Enter');
    await expect(page.getByLabel('Nombre del Job')).toBeFocused();
    await page.getByLabel('Ruta en el equipo').fill('\\\\nas\\fotos');
    await page.keyboard.press('Enter');
    await expect(page.getByTestId('job-form').getByRole('alert')).toContainText(NETWORK_TEXT);
    for (const scheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme: scheme });
      await expectNoA11yViolations(page, `job form ${scheme}`);
    }
    await page.getByRole('button', { name: 'Cancelar', exact: true }).focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('button', { name: 'Editar', exact: true })).toBeFocused();
  });
});
