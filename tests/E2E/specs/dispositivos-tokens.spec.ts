import { test, expect } from '../support/fixtures';
import { breakDevice, issueLinkCode, linkDevice, listDevices, redeemLinkCode, refresh, revokeDevice } from '../support/devices';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';

// Issue 0037: screens of Devices (/devices) and Tokens (/tokens), and the admin view of a user's Devices.
const RELINK_WARNING = 'Si sospechas un robo, revoca el Dispositivo en lugar de revincularlo';
const FORCE_RELINK = 'Este equipo no llegó a conectarse';

test.describe('Dispositivos', () => {
  test('vincular: el código se muestra con su caducidad y el Dispositivo aparece al canjearlo', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-vincular');
    await login(page, user.userName, userPassword);
    await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Dispositivos' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Dispositivos');
    await expect(page.getByTestId('devices-empty')).toBeVisible();

    await page.getByRole('button', { name: 'Vincular dispositivo' }).click();
    const code = page.getByTestId('link-code');
    await expect(code).toHaveText(/^[0-9A-Z]{4}-[0-9A-Z]{4}$/);
    await expect(page.getByTestId('link-code-countdown')).toContainText(/Caduca en \d+:\d\d/);
    await expect(page.getByTestId('link-server-url')).toHaveText(new URL(page.url()).origin);

    await redeemLinkCode((await code.textContent())!.trim(), 'Sobremesa', 'windows');
    await page.getByRole('button', { name: 'Actualizar la lista' }).click();
    const row = page.getByTestId('device-row');
    await expect(row).toHaveCount(1);
    await expect(row.getByTestId('device-name')).toHaveText('Sobremesa');
    await expect(row.getByTestId('device-status')).toHaveText('Activo');
    await expect(row.getByRole('button', { name: 'Revincular' })).toHaveCount(0);
  });

  test.describe('caducidad del código', () => {
    // The response is shortened in the browser; route() does not see what the service worker forwards.
    test.use({ serviceWorkers: 'block' });

    test('al caducar la pantalla lo indica y ofrece generar otro', async ({ page }) => {
      const user = await createActiveUser('user', 'e2e-caduca');
      await page.route('**/api/devices/link-codes', async (route) => {
        const response = await route.fetch();
        const body = (await response.json()) as { expiresAt: string };
        const serverNow = Date.parse(response.headers()['date'] ?? new Date().toUTCString());
        await route.fulfill({ response, json: { ...body, expiresAt: new Date(serverNow + 2_000).toISOString() } });
      });
      await login(page, user.userName, userPassword);
      await page.goto('/devices');
      await page.getByRole('button', { name: 'Vincular dispositivo' }).click();
      await expect(page.getByTestId('link-code')).toBeVisible();

      await expect(page.getByTestId('link-code-expired')).toHaveText('El código ha caducado. Genera otro si todavía no lo has usado.');
      await expect(page.getByTestId('link-code')).toHaveCount(0);
      await page.unroute('**/api/devices/link-codes');
      await page.getByRole('button', { name: 'Generar otro código' }).click();
      await expect(page.getByTestId('link-code')).toHaveText(/^[0-9A-Z]{4}-[0-9A-Z]{4}$/);
    });
  });

  test('revincular un Dispositivo en relink_required: sigue habiendo un único «Portátil», activo (Q34, Q65)', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-revincular');
    const bearer = await accessTokenFor(user.userName, userPassword);
    await breakDevice(await linkDevice(bearer, 'Portátil', 'linux'));
    const active = await linkDevice(bearer, 'Móvil', 'android');
    const revoked = await linkDevice(bearer, 'Viejo', 'windows');
    await revokeDevice(bearer, revoked.device_id);
    expect(active.device_id).toBeTruthy();

    await login(page, user.userName, userPassword);
    await page.goto('/devices');
    const laptop = page.getByTestId('device-row').filter({ hasText: 'Portátil' });
    await expect(laptop.getByTestId('device-status')).toHaveText('Pendiente de revincular');
    await expect(laptop.getByTestId('relink-warning')).toHaveText(RELINK_WARNING);
    await expect(laptop.getByRole('button', { name: 'Revocar' })).toBeEnabled();
    for (const other of ['Móvil', 'Viejo']) {
      await expect(page.getByTestId('device-row').filter({ hasText: other }).getByRole('button', { name: 'Revincular' })).toHaveCount(0);
    }

    await laptop.getByRole('button', { name: 'Revincular' }).click();
    const panel = page.locator('app-link-code-panel');
    await expect(panel.getByRole('heading', { level: 2 })).toHaveText('Código para revincular «Portátil»');
    await redeemLinkCode((await panel.getByTestId('link-code').textContent())!.trim(), 'Portátil', 'linux');

    await page.getByRole('button', { name: 'Actualizar la lista' }).click();
    await expect(laptop).toHaveCount(1);
    await expect(laptop.getByTestId('device-status')).toHaveText('Activo');
    await expect(page.getByTestId('device-row')).toHaveCount(3);
    await expect(laptop.getByRole('button', { name: 'Revincular' })).toHaveCount(0);
  });

  test('si el Dispositivo ya no está pendiente, el servidor responde 409 y la lista se refresca', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-409');
    const bearer = await accessTokenFor(user.userName, userPassword);
    const broken = await linkDevice(bearer, 'Portátil');
    await breakDevice(broken);

    await login(page, user.userName, userPassword);
    await page.goto('/devices');
    const laptop = page.getByTestId('device-row').filter({ hasText: 'Portátil' });
    await expect(laptop.getByRole('button', { name: 'Revincular' })).toBeVisible();

    // Another tab relinks it meanwhile.
    await redeemLinkCode(await issueLinkCode(bearer, broken.device_id), 'Portátil', 'linux');
    await laptop.getByRole('button', { name: 'Revincular' }).click();
    await expect(page.getByRole('alert')).toHaveText('El Dispositivo ya no está pendiente de revincular');
    await expect(laptop.getByTestId('device-status')).toHaveText('Activo');
    await expect(laptop.getByRole('button', { name: 'Revincular' })).toHaveCount(0);
    await expect(page.getByTestId('link-code')).toHaveCount(0);
  });

  test('aviso al vincular con Dispositivos pendientes de revincular, y se puede continuar', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-aviso');
    const bearer = await accessTokenFor(user.userName, userPassword);
    await breakDevice(await linkDevice(bearer, 'Portátil'));

    await login(page, user.userName, userPassword);
    await page.goto('/devices');
    await page.getByRole('button', { name: 'Vincular dispositivo' }).click();
    const warning = page.getByRole('alertdialog');
    await expect(warning).toContainText('Portátil');
    await expect(warning).toContainText('«Revincular»');
    await warning.getByRole('button', { name: 'Generar un código nuevo' }).click();
    await expect(page.locator('app-link-code-panel').getByRole('heading', { level: 2 })).toHaveText('Código de vinculación');
    await expect(page.getByTestId('link-code')).toHaveText(/^[0-9A-Z]{4}-[0-9A-Z]{4}$/);
  });

  // Issue 0135 (Q69): an agent that lost the response of the redemption leaves an active Device nobody can use.
  test('«Este equipo no llegó a conectarse» solo en activos: la fila pasa a pendiente con «Revincular» y la credencial deja de valer', async ({
    page,
  }) => {
    const user = await createActiveUser('user', 'e2e-forzar');
    const bearer = await accessTokenFor(user.userName, userPassword);
    const lost = await linkDevice(bearer, 'Portátil', 'linux');
    await breakDevice(await linkDevice(bearer, 'Móvil', 'android'));
    const revoked = await linkDevice(bearer, 'Viejo', 'windows');
    await revokeDevice(bearer, revoked.device_id);

    await login(page, user.userName, userPassword);
    await page.goto('/devices');
    const laptop = page.getByTestId('device-row').filter({ hasText: 'Portátil' });
    await expect(laptop.getByTestId('device-status')).toHaveText('Activo');
    for (const other of ['Móvil', 'Viejo']) {
      await expect(page.getByTestId('device-row').filter({ hasText: other }).getByRole('button', { name: FORCE_RELINK })).toHaveCount(0);
    }

    await laptop.getByRole('button', { name: FORCE_RELINK }).click();
    const confirm = page.getByRole('alertdialog');
    await expect(confirm).toContainText('dejará de funcionar hasta que lo revincules');
    await confirm.getByRole('button', { name: 'Pasar a pendiente de revincular' }).click();
    await expect(page.getByRole('status').filter({ hasText: '«Portátil» está pendiente de revincular' })).toBeVisible();
    await expect(laptop.getByTestId('device-status')).toHaveText('Pendiente de revincular');
    await expect(laptop.getByRole('button', { name: FORCE_RELINK })).toHaveCount(0);
    expect((await refresh(lost.refresh_token)).ok).toBe(false);
    expect((await listDevices(bearer)).find((d) => d.id === lost.device_id)?.status).toBe('relink_required');

    await laptop.getByRole('button', { name: 'Revincular' }).click();
    const panel = page.locator('app-link-code-panel');
    await expect(panel.getByRole('heading', { level: 2 })).toHaveText('Código para revincular «Portátil»');
    const relinked = await redeemLinkCode((await panel.getByTestId('link-code').textContent())!.trim(), 'Portátil', 'linux');
    expect(relinked.device_id).toBe(lost.device_id);
    await page.getByRole('button', { name: 'Actualizar la lista' }).click();
    await expect(laptop.getByTestId('device-status')).toHaveText('Activo');
    await expect(page.getByTestId('device-row')).toHaveCount(3);
  });

  test('revocar con confirmación', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-revocar-disp');
    await linkDevice(await accessTokenFor(user.userName, userPassword), 'Tableta', 'android');
    await login(page, user.userName, userPassword);
    await page.goto('/devices');
    const row = page.getByTestId('device-row').filter({ hasText: 'Tableta' });
    await row.getByRole('button', { name: 'Revocar' }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Revocar' }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Dispositivo revocado' })).toBeVisible();
    await expect(row.getByTestId('device-status')).toHaveText('Revocado');
  });
});

test.describe('Tokens', () => {
  test('emitir un Token con read a 30 días: el secreto se ve una vez y luego solo el prefijo', async ({ page, context }) => {
    await context.grantPermissions(['clipboard-read', 'clipboard-write']);
    const user = await createActiveUser('user', 'e2e-token');
    const node = await personalRootNodeId(user.userName);
    await login(page, user.userName, userPassword);
    await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Tokens' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Tokens');

    const form = page.locator('form');
    for (const forbidden of ['share', 'admin', 'token.issue']) await expect(form).not.toContainText(forbidden);

    await page.getByLabel('Nombre', { exact: true }).fill('Copias del NAS');
    await page.getByLabel('Leer (read)').check();
    await page.getByLabel('Identificadores de Nodo').fill(node);
    await page.getByRole('button', { name: 'Emitir el Token' }).click();

    const dialog = page.getByRole('dialog', { name: 'Token «Copias del NAS»' });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByTestId('one-time-link-notice')).toContainText('No se volverá a mostrar');
    const secret = await dialog.getByRole('textbox').inputValue();
    expect(secret).toMatch(/^dc_ak_[A-Za-z0-9]{12}_.+$/);
    await dialog.getByRole('button', { name: 'Copiar el token' }).click();
    expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(secret);
    await dialog.getByRole('button', { name: 'Cerrar' }).click();
    await expect(dialog).toHaveCount(0);

    const row = page.getByTestId('token-row').filter({ hasText: 'Copias del NAS' });
    await expect(row.getByTestId('token-prefix')).toHaveText(`${secret.slice(0, 18)}_…`);
    await expect(row.getByTestId('token-status')).toHaveText('Vigente');
    await expect(page.locator('body')).not.toContainText(secret);
    const expires = await row.getByTestId('token-expires').textContent();
    expect(expires).toBeTruthy();
  });

  test('revocar un Token tras confirmar', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-revocar-token');
    const node = await personalRootNodeId(user.userName);
    await login(page, user.userName, userPassword);
    await page.goto('/tokens');
    await page.getByLabel('Nombre', { exact: true }).fill('Temporal');
    await page.getByLabel('Leer (read)').check();
    await page.getByLabel('Identificadores de Nodo').fill(node);
    await page.getByRole('button', { name: 'Emitir el Token' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Cerrar' }).click();

    const row = page.getByTestId('token-row').filter({ hasText: 'Temporal' });
    await row.getByRole('button', { name: 'Revocar' }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Revocar' }).click();
    await expect(row.getByTestId('token-status')).toHaveText('Revocado');
    await expect(row.getByRole('button', { name: 'Revocar' })).toHaveCount(0);
  });
});

test.describe('Dispositivos y Tokens de otro usuario', () => {
  test('el superadmin los ve desde el detalle del usuario y solo puede revocarlos', async ({ page }) => {
    const target = await createActiveUser('user', 'e2e-ajeno');
    await linkDevice(await accessTokenFor(target.userName, userPassword), 'Portátil de Lucía');
    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`/admin/users/${target.id}`);
    await page.getByRole('link', { name: 'Ver sus Dispositivos' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(`Dispositivos de ${target.displayName}`);
    const row = page.getByTestId('device-row');
    await expect(row).toHaveCount(1);
    await expect(page.getByRole('button', { name: 'Vincular dispositivo' })).toHaveCount(0);
    await row.getByRole('button', { name: 'Revocar' }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Revocar' }).click();
    await expect(row.getByTestId('device-status')).toHaveText('Revocado');
    expect((await listDevices(await accessTokenFor(target.userName, userPassword)))[0].status).toBe('revoked');
  });

  test('un user que navega a los Dispositivos de otro es redirigido con el aviso de permiso denegado', async ({ page }) => {
    const other = await createActiveUser('user', 'e2e-otro');
    const user = await createActiveUser('user', 'e2e-curioso');
    await login(page, user.userName, userPassword);
    await page.goto(`/admin/users/${other.id}/devices`);
    await expect(page).toHaveURL(/\/files$/);
    await expect(page.locator('dc-notice').getByText('No tienes permiso para ver esta página')).toBeVisible();
    await expect(page.getByTestId('device-row')).toHaveCount(0);
  });
});
