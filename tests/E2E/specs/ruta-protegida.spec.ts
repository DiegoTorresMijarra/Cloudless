import { test, expect } from '../support/fixtures';

test.describe('Acceso denegado a una ruta protegida', () => {
  // Template: enable when E1 (issue 0035 and the authentication issues) provides login and guards.
  test.fixme(true, 'pendiente hasta E1 (0035)');

  test('un usuario sin sesión es redirigido a login al abrir una ruta protegida', async ({ page }) => {
    await page.goto('/spaces'); // replace with a real protected route in E1
    await expect(page).toHaveURL(/\/login/);
  });
});
