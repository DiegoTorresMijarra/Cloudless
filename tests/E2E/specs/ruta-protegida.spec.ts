import { test, expect } from '../support/fixtures';
import { createActiveUser, userPassword } from '../support/identity';
import { submitLogin } from '../support/pages';

// Issue 0035: guards of the PWA (no Session goes to /login and comes back after the login).
test.describe('Acceso denegado a una ruta protegida', () => {
  test('un usuario sin sesión es redirigido a login y, tras entrar, vuelve a /account', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-ruta');

    await page.goto('/account');
    await expect(page).toHaveURL(/\/login$/);

    await submitLogin(page, user.userName, userPassword);
    await expect(page).toHaveURL(/\/account$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Tu cuenta');
    await expect(page.getByTestId('profile-username')).toHaveText(user.userName);
    await expect(page.getByTestId('session').filter({ hasText: 'Esta sesión' })).toHaveCount(1);
  });
});
