import { test, expect } from '../support/fixtures';
import { createActiveUser, superadmin, userPassword } from '../support/identity';
import { login } from '../support/pages';

// Issue 0035: the admin menu follows `role` from /api/me; /admin is guarded.
test.describe('Menú de administración según el rol', () => {
  test('un user no ve la administración y /admin redirige a inicio con aviso', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-rol');
    await login(page, user.userName, userPassword);

    const nav = page.getByRole('navigation', { name: 'Principal' });
    await expect(nav.getByRole('link', { name: 'Cuenta' })).toBeVisible();
    await expect(nav.getByRole('link', { name: 'Administración' })).toHaveCount(0);

    await page.goto('/admin');
    await expect(page).toHaveURL(/\/files$/);
    await expect(page.locator('dc-notice').getByText('No tienes permiso para ver esta página')).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Administración' })).toHaveCount(0);
  });

  test('el superadmin ve la administración', async ({ page }) => {
    await login(page, superadmin.userName, superadmin.password);
    const nav = page.getByRole('navigation', { name: 'Principal' });
    await nav.getByRole('link', { name: 'Administración' }).click();
    await expect(page).toHaveURL(/\/admin$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Administración');
  });
});
