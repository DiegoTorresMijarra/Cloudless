import type { Page } from '@playwright/test';
import { assignUserToAdmin } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { pwaUrl } from '../support/config';
import { revokeDevice } from '../support/devices';
import { test, expect } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { createJob, jobBody, setUp } from '../support/jobs';
import { login } from '../support/pages';

// Issue 0211: «Límite de subida» of a Device and the help text of «Ejecutar ahora».
type Owner = Awaited<ReturnType<typeof setUp>>;

const section = (page: Page) => page.getByTestId('bandwidth-section');
const current = (page: Page) => page.getByTestId('bandwidth-current');
const choice = (page: Page) => section(page).getByRole('combobox', { name: 'Límite', exact: true });
const other = (page: Page) => section(page).getByRole('textbox', { name: 'Mbit/s', exact: true });
const save = (page: Page) => section(page).getByRole('button', { name: 'Guardar límite', exact: true }).click();

const settingsUrl = (owner: Owner) => `${pwaUrl}/api/backup/devices/${owner.deviceId}/settings`;

async function stored(owner: Owner, token = owner.bearer): Promise<{ uploadBandwidthLimitBytesPerSecond: number | null; version: number }> {
  const response = await fetch(settingsUrl(owner), { headers: { authorization: `Bearer ${token}` } });
  return (await response.json()) as { uploadBandwidthLimitBytesPerSecond: number | null; version: number };
}

async function put(owner: Owner, limit: number | null, token = owner.bearer): Promise<Response> {
  const { version } = await stored(owner);
  return fetch(settingsUrl(owner), {
    method: 'PUT',
    headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json', 'if-match': `"${version}"` },
    body: JSON.stringify({ uploadBandwidthLimitBytesPerSecond: limit }),
  });
}

async function openDevice(page: Page, owner: Owner): Promise<void> {
  await login(page, owner.user.userName, userPassword);
  await page.goto(`/devices/${owner.deviceId}/jobs`);
  await expect(current(page)).toContainText('Sin límite');
}

async function axe(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

test.describe('Límite de subida', () => {
  test('se fija 10 Mbit/s, un valor propio y se vuelve a sin límite @mobile', async ({ page }) => {
    const owner = await setUp();
    await createJob(owner.bearer, jobBody(owner.deviceId, owner.targetId));
    await openDevice(page, owner);
    await expect(page.getByText('El agente lo ejecuta aunque no se cumplan «solo Wi-Fi» y «solo cargando».')).toBeVisible();
    await expect(section(page)).toContainText('El límite lo aplica solo el agente');

    await choice(page).selectOption({ label: '10 Mbit/s' });
    const request = page.waitForRequest((r) => r.method() === 'PUT' && r.url().endsWith('/settings'));
    await save(page);
    expect((await request).postDataJSON()).toEqual({ uploadBandwidthLimitBytesPerSecond: 1250000 });
    expect((await request).headers()['if-match']).toMatch(/^"\d+"$/);
    await expect(current(page)).toContainText('10 Mbit/s');

    await choice(page).selectOption({ label: 'Otro' });
    await other(page).fill('3');
    await save(page);
    await expect(current(page)).toContainText('3 Mbit/s');
    expect((await stored(owner)).uploadBandwidthLimitBytesPerSecond).toBe(375000);

    await choice(page).selectOption({ label: 'Sin límite' });
    await save(page);
    await expect(current(page)).toContainText('Sin límite');
    expect((await stored(owner)).uploadBandwidthLimitBytesPerSecond).toBeNull();
    await axe(page, 'upload limit');
  });

  test('no envía un valor bajo el mínimo y avisa de un cambio concurrente sin perder lo escrito', async ({ page }) => {
    const owner = await setUp();
    await openDevice(page, owner);
    let puts = 0;
    page.on('request', (r) => {
      if (r.method() === 'PUT') puts++;
    });
    await choice(page).selectOption({ label: 'Otro' });
    await other(page).fill('0,1');
    await save(page);
    await expect(page.getByTestId('bandwidth-invalid')).toContainText('El mínimo es 0,524288 Mbit/s');
    expect(puts).toBe(0);
    await axe(page, 'upload limit invalid');

    expect((await put(owner, 2500000)).status).toBe(204);
    await other(page).fill('3');
    await save(page);
    await expect(section(page).getByRole('alert')).toContainText('Alguien lo cambió: recarga');
    await expect(other(page)).toHaveValue('3');
    await section(page).getByRole('button', { name: 'Recargar', exact: true }).click();
    await expect(current(page)).toContainText('20 Mbit/s');
    await expect(other(page)).toHaveValue('3');
    await save(page);
    await expect(current(page)).toContainText('3 Mbit/s');
  });

  test('un Dispositivo revocado no admite un límite nuevo', async ({ page }) => {
    const owner = await setUp();
    await openDevice(page, owner);
    await revokeDevice(owner.bearer, owner.deviceId);
    await choice(page).selectOption({ label: '10 Mbit/s' });
    await save(page);
    await expect(section(page).getByRole('alert')).toContainText('El Dispositivo ya no está activo');
  });

  test('el admin gestor y el superadmin lo ven sin poder cambiarlo', async ({ page }) => {
    const owner = await setUp();
    expect((await put(owner, 1250000)).status).toBe(204);
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const ana = await createActiveUser('admin', 'e2e-ana');
    await assignUserToAdmin(root, ana.id, owner.user.id);
    const denied = await put(owner, null, await accessTokenFor(ana.userName, userPassword));
    expect([denied.status, ((await denied.json()) as { code: string }).code]).toEqual([403, 'device_settings_not_manageable']);

    for (const [userName, password] of [
      [ana.userName, userPassword],
      [superadmin.userName, superadmin.password],
    ]) {
      await page.context().clearCookies();
      await login(page, userName, password);
      await page.goto(`/devices/${owner.deviceId}/jobs?userId=${owner.user.id}`);
      await expect(current(page)).toContainText('10 Mbit/s');
      await expect(section(page)).toContainText('Solo el propietario puede cambiarlo');
      await expect(choice(page)).toHaveCount(0);
      await expect(section(page).getByRole('button', { name: 'Guardar límite' })).toHaveCount(0);
      await axe(page, 'upload limit read only');
    }
  });
});
