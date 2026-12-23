import type { Page, Route } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { linkDevice } from '../support/devices';
import { test, expect } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api, createFolder } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';

// Issue 0168: the health panel (/admin/health). Some states cannot be produced in the test server (a Job overdue since
// yesterday, a full disk, a failing module), so the real answer is fetched and only those fields are changed.
// page.route does not see the requests of a service worker.
test.use({ serviceWorkers: 'block' });

const card = (page: Page, id: string) => page.getByTestId(`health-${id}`);
const GB = 1024 ** 3;

async function patch<T>(page: Page, part: string, change: (body: T) => void): Promise<void> {
  await page.route(`**/api/admin/health/${part}`, async (route: Route) => {
    const response = await route.fetch();
    const body = (await response.json()) as T;
    change(body);
    await route.fulfill({ response, json: body });
  });
}

/** A user with a Device called «Portátil» and one Job. */
async function deviceWithJob() {
  const user = await createActiveUser('user', 'lucia');
  const bearer = await accessTokenFor(user.userName, userPassword);
  const device = await linkDevice(bearer, 'Portátil', 'windows');
  const targetId = await createFolder(bearer, await personalRootNodeId(user.userName), 'Copias');
  const response = await api(bearer, 'POST', '/api/backup/jobs', {
    deviceId: device.device_id,
    name: 'Documentos',
    targetFolderId: targetId,
    sources: [{ name: 'Docs', clientPath: 'C:\\Users\\lucia\\Documentos' }],
    schedule: { kind: 'interval', intervalMinutes: 60, timeZone: 'Europe/Madrid', wifiOnly: false, chargingOnly: false },
    deleteMode: 'keep',
  });
  expect(response.status).toBe(201);
  return { user, deviceId: device.device_id };
}

async function openPanel(page: Page): Promise<void> {
  await login(page, superadmin.userName, superadmin.password);
  await expect(page).toHaveURL(/\/files$/);
  await page.goto('/admin/health');
  await expect(card(page, 'storage').getByTestId('health-time')).toBeVisible();
  await expect(card(page, 'devices').getByTestId('health-time')).toBeVisible();
}

interface Backup {
  devices: { deviceId: string; jobs: { overdueSince?: string }[] }[];
}

test.describe('Panel de salud @mobile', () => {
  test('un Dispositivo con un Job atrasado sale el primero, marcado y con enlace a sus Jobs', async ({ page }) => {
    const { user, deviceId } = await deviceWithJob();
    await patch<Backup>(page, 'backup', (body) => {
      body.devices.find((d) => d.deviceId === deviceId)!.jobs[0].overdueSince = new Date(Date.now() - 86_400_000).toISOString();
    });
    await openPanel(page);

    const first = card(page, 'devices').getByTestId('health-device').first();
    await expect(first.getByRole('heading', { level: 3 })).toHaveText('Portátil');
    await expect(first).toContainText(user.userName);
    await expect(first).toContainText('Atrasado desde');
    await first.getByRole('link', { name: 'Ver los Jobs de Portátil' }).click();
    await expect(page).toHaveURL(new RegExp(`/devices/${deviceId}/jobs\\?userId=`));
    await expect(page.getByRole('heading', { level: 1 })).toContainText('Copias');
  });

  test('un disco con el 5 % libre se resalta con «Queda poco espacio»', async ({ page }) => {
    await patch<{ blobStore: { totalBytes: number; freeBytes: number; warn: boolean } }>(page, 'storage', (body) => {
      Object.assign(body.blobStore, { totalBytes: 100 * GB, freeBytes: 5 * GB, warn: true });
    });
    await openPanel(page);
    await expect(card(page, 'storage')).toContainText('5 GB libres de 100 GB');
    await expect(card(page, 'storage')).toContainText('Queda poco espacio');
    await expect(card(page, 'storage')).toHaveAttribute('data-warn', 'true');
  });

  test('error: si la consulta de Ingest falla, las demás tarjetas se ven', async ({ page }) => {
    let down = true;
    await page.route('**/api/admin/health/ingest', (route) =>
      down ? route.fulfill({ status: 503, headers: { 'retry-after': '120' }, json: {} }) : route.continue(),
    );
    await openPanel(page);

    const staging = card(page, 'staging');
    await expect(staging).toContainText('No se pudo cargar');
    await expect(card(page, 'storage')).toContainText('libres de');
    await expect(card(page, 'devices')).toBeVisible();

    down = false;
    await staging.getByRole('button', { name: 'Reintentar' }).click();
    await expect(staging).toContainText('libres de');
    await expect(staging.getByRole('heading', { level: 2 })).toBeFocused();
  });

  test('se recorre con el teclado y axe no encuentra infracciones', async ({ page }) => {
    await deviceWithJob();
    await patch<{ blobStore: { warn: boolean } }>(page, 'storage', (body) => (body.blobStore.warn = true));
    await openPanel(page);
    await expect(card(page, 'storage')).toContainText('Queda poco espacio');
    await expect(card(page, 'devices').getByTestId('health-device').first()).toBeVisible();

    const refresh = page.getByRole('button', { name: 'Actualizar', exact: true });
    await refresh.focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('main').getByRole('status').filter({ hasText: 'Panel actualizado' })).toBeVisible();
    await expect(refresh).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(card(page, 'devices').getByRole('link').first()).toBeFocused();

    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme });
      await expectNoA11yViolations(page, `salud (${colorScheme})`);
    }
  });
});

test.describe('Panel de salud: recarga y acceso', () => {
  test('se recarga cada 60 s solo con la página visible', async ({ page }) => {
    let requests = 0;
    page.on('request', (request) => {
      if (request.url().endsWith('/api/admin/health/storage')) requests++;
    });
    await page.clock.install();
    await openPanel(page);
    expect(requests).toBe(1);

    const time = card(page, 'storage').getByTestId('health-time');
    const first = (await time.textContent())!;
    await page.clock.fastForward(60_000);
    // The time on the card changes once the answer is in: only then is the next request not an overlapping one.
    await expect(time).not.toHaveText(first);
    expect(requests).toBe(2);

    const visibility = (state: string) =>
      page.evaluate((value) => {
        Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => value });
        document.dispatchEvent(new Event('visibilitychange'));
      }, state);
    await visibility('hidden');
    await page.clock.fastForward(180_000);
    await visibility('visible');
    // Only the catch-up of the return: none while hidden.
    await expect.poll(() => requests).toBe(3);
  });

  test('un admin vuelve a /files con el aviso y la API responde 403', async ({ page }) => {
    const marta = await createActiveUser('admin', 'marta');
    await login(page, marta.userName, userPassword);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Archivos');
    await page.goto('/admin/health');
    await expect(page).toHaveURL(/\/files$/);
    await expect(page.locator('dc-notice').getByText('No tienes permiso para ver esta página')).toBeVisible();

    const bearer = await accessTokenFor(marta.userName, userPassword);
    for (const part of ['storage', 'ingest', 'backup']) {
      const response = await api(bearer, 'GET', `/api/admin/health/${part}`);
      expect(response.status).toBe(403);
      expect(await response.json()).toMatchObject({ code: 'superadmin_required' });
    }
  });
});
