import { test, expect } from '../support/fixtures';
import { assignSpaceToAdmin, assignUserToAdmin, createSpace, uniqueName } from '../support/authorization';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { login } from '../support/pages';

// Issue 0095: admin assignments (panel in /admin/users/:id and /admin/assignments).
test.describe('Asignaciones de admin', () => {
  test('el superadmin asigna un Espacio a un admin: aparece con origen manual', async ({ page }) => {
    const marta = await createActiveUser('admin', 'e2e-marta');
    const owner = await createActiveUser('user', 'e2e-lucia');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const space = await createSpace(root, uniqueName('Lucía'), owner.id);

    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`/admin/users/${marta.id}`);
    const panel = page.locator('app-admin-assignments-panel');
    await panel.getByLabel('Asignar un Espacio').getByRole('combobox').selectOption({ label: space.name });
    await panel.getByLabel('Asignar un Espacio').getByRole('button').click();

    const row = panel.getByTestId('assigned-space').filter({ hasText: space.name });
    await expect(row).toHaveCount(1);
    await expect(row).toHaveAttribute('data-origin', 'manual');
  });

  test('quitar un Espacio alcanzable por su propietario muestra el motivo y mantiene la asignación', async ({ page }) => {
    const marta = await createActiveUser('admin', 'e2e-marta');
    const owner = await createActiveUser('user', 'e2e-dueno');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const space = await createSpace(root, uniqueName('Casa'), owner.id);
    await assignSpaceToAdmin(root, marta.id, space.id);
    await assignUserToAdmin(root, marta.id, owner.id);

    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`/admin/users/${marta.id}`);
    const panel = page.locator('app-admin-assignments-panel');
    await panel.getByRole('button', { name: `Quitar el Espacio ${space.name}` }).click();

    await expect(panel.getByRole('alert')).toContainText(`porque tiene asignado a su propietario, ${owner.userName}`);
    await expect(panel.getByTestId('assigned-space').filter({ hasText: space.name })).toHaveCount(1);
  });

  test('un admin ve sus asignaciones en solo lectura', async ({ page }) => {
    const marta = await createActiveUser('admin', 'e2e-marta');
    const pablo = await createActiveUser('user', 'e2e-pablo');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    await assignUserToAdmin(root, marta.id, pablo.id);

    await login(page, marta.userName, userPassword);
    await page.goto('/admin/assignments');
    await expect(page.getByRole('heading', { level: 1, name: 'Mis asignaciones' })).toBeVisible();
    await expect(page.getByTestId('assigned-user').filter({ hasText: pablo.userName })).toHaveCount(1);
    await expect(page.getByRole('button', { name: /^Quitar/ })).toHaveCount(0);
  });

  test('un user no ve entradas de administración', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-sin-admin');
    await login(page, user.userName, userPassword);
    await page.goto('/admin');
    await expect(page.getByRole('link', { name: /Grupos|Mis asignaciones/ })).toHaveCount(0);
  });
});
