import { test, expect } from '../support/fixtures';
import { createActiveUser, invitationToken, superadmin, uniqueUserName, userPassword } from '../support/identity';
import { login, submitLogin } from '../support/pages';

// Issue 0036: user administration screens (/admin/users, /admin/users/new, /admin/users/:id).
test.describe('Administración de usuarios', () => {
  test('alta con invitación: el enlace se muestra una vez, se copia y la persona activa su cuenta', async ({ page, context, browser }) => {
    await context.grantPermissions(['clipboard-read', 'clipboard-write']);
    const userName = uniqueUserName('lucia');
    const displayName = `Lucía ${userName}`;

    await login(page, superadmin.userName, superadmin.password);
    await page.goto('/admin');
    await page.getByRole('main').getByRole('link', { name: 'Usuarios', exact: true }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Usuarios');
    await page.getByRole('link', { name: 'Nuevo usuario' }).click();

    await page.getByLabel('Nombre de usuario').fill(userName);
    await page.getByLabel('Nombre visible').fill(displayName);
    await page.getByLabel('Rol').selectOption({ label: 'Usuario' });
    await page.getByRole('button', { name: 'Crear el usuario' }).click();

    const dialog = page.getByRole('dialog', { name: `Invitación para ${displayName}` });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByTestId('one-time-link-notice')).toContainText('No se volverá a mostrar');
    await expect(dialog.getByTestId('one-time-link-expiry')).toContainText('Caduca el');
    const link = await dialog.getByLabel('Enlace de invitación').inputValue();
    expect(link).toMatch(/\/invitation#.+/);

    await dialog.getByRole('button', { name: 'Copiar el enlace' }).click();
    await expect(dialog.getByRole('status')).toHaveText('Enlace copiado');
    expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(link);

    await dialog.getByRole('button', { name: 'Cerrar' }).click();
    await expect(dialog).toHaveCount(0);

    // The detail of the new account: pending, with no link on screen, only the option to regenerate it.
    await expect(page).toHaveURL(/\/admin\/users\/[0-9a-f-]+$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(displayName);
    await expect(page.getByTestId('user-status')).toHaveText('Pendiente de activación');
    await expect(page.getByRole('button', { name: 'Regenerar invitación' })).toBeVisible();
    await expect(page.locator('body')).not.toContainText('/invitation#');
    await expect(page.getByRole('textbox', { name: 'Enlace de invitación' })).toHaveCount(0);

    // The list shows it as pending.
    await page.getByRole('link', { name: 'Volver a Usuarios' }).click();
    const row = page.getByTestId('user-row');
    await expect(row.first()).toBeVisible();
    await page.getByLabel('Buscar').fill(userName);
    await expect(page.getByLabel('Buscar')).toHaveValue(userName);
    await page.getByRole('button', { name: 'Filtrar' }).click();
    await expect(row).toHaveCount(1);
    await expect(row).toContainText(displayName);
    await expect(row).toContainText('Pendiente de activación');

    // The invited person, in another browser, accepts the invitation and logs in.
    const guestContext = await browser.newContext();
    try {
      const guest = await guestContext.newPage();
      await guest.goto(`/invitation#${invitationToken(link)}`);
      await expect(guest.getByRole('heading', { level: 1 })).toHaveText('Activa tu cuenta');
      await guest.getByLabel('Contraseña nueva').fill(userPassword);
      await guest.getByLabel('Repite la contraseña').fill(userPassword);
      await guest.getByRole('button', { name: 'Guardar la contraseña' }).click();
      await expect(guest.getByRole('status')).toHaveText('Tu cuenta está activa. Ya puedes iniciar sesión.');
      await guest.getByRole('link', { name: 'Iniciar sesión' }).click();
      await submitLogin(guest, userName, userPassword);
      await expect(guest.getByTestId('user-display-name')).toHaveText(displayName);
    } finally {
      await guestContext.close();
    }

    // Back in the list, the account is active.
    await page.getByRole('button', { name: 'Filtrar' }).click();
    await expect(row).toContainText('Activo');
  });

  test('desactivar con confirmación deja la cuenta desactivada con 0 Dispositivos y 0 Tokens', async ({ page }) => {
    const target = await createActiveUser('user', 'e2e-desactivar');
    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`/admin/users/${target.id}`);
    await expect(page.getByTestId('user-status')).toHaveText('Activo');

    // Cancelling changes nothing.
    await page.getByRole('button', { name: 'Desactivar' }).click();
    const confirm = page.getByRole('alertdialog', { name: `¿Desactivar a ${target.displayName}?` });
    await expect(confirm).toBeVisible();
    await confirm.getByRole('button', { name: 'Cancelar' }).click();
    await expect(confirm).toHaveCount(0);
    await expect(page.getByTestId('user-status')).toHaveText('Activo');

    await page.getByRole('button', { name: 'Desactivar' }).click();
    await confirm.getByRole('button', { name: 'Desactivar' }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Usuario desactivado' })).toBeVisible();
    await expect(page.getByTestId('user-status')).toHaveText('Desactivado');
    await expect(page.getByTestId('user-devices')).toHaveText('0');
    await expect(page.getByTestId('user-tokens')).toHaveText('0');
    await expect(page.getByRole('button', { name: 'Reactivar' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Desactivar' })).toHaveCount(0);
  });

  // Issue 0080: an admin only sees and manages the users assigned to them, and an admin can never be assigned (409
  // target_not_assignable), so another admin's detail answers 403 user_not_manageable and the page shows the refusal.
  test('un admin que abre el detalle de otro admin recibe el rechazo y no ve datos ni botones de gestión', async ({ page }) => {
    const actor = await createActiveUser('admin', 'e2e-admin-actor');
    const other = await createActiveUser('admin', 'e2e-admin-otro');
    await login(page, actor.userName, userPassword);

    await page.goto(`/admin/users/${other.id}`);
    await expect(page.getByRole('alert')).toContainText('No puedes gestionar esta cuenta');
    await expect(page.getByTestId('user-role')).toHaveCount(0);
    await expect(page.getByText(other.displayName)).toHaveCount(0);
    for (const name of ['Desactivar', 'Generar enlace de restablecimiento', 'Cambiar el rol', 'Guardar el nombre']) {
      await expect(page.getByRole('button', { name })).toHaveCount(0);
    }
  });

  test('un user que navega a /admin/users vuelve a inicio con el aviso de permiso denegado', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-sin-permiso');
    await login(page, user.userName, userPassword);

    await page.goto('/admin/users');
    await expect(page).toHaveURL(/\/files$/);
    await expect(page.locator('dc-notice').getByText('No tienes permiso para ver esta página')).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Usuarios' })).toHaveCount(0);
  });
});
