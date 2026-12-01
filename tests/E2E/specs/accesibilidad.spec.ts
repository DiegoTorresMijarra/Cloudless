import { test, expect } from '../support/fixtures';
import { expectNoSeriousA11yViolations } from '../support/axe';
import { createActiveUser, createUser, invitationToken, superadmin, uniqueUserName, userPassword } from '../support/identity';
import { login, submitLogin } from '../support/pages';

// Issue 0035: screens of the authentication shell without serious or critical axe violations (WCAG 2.1 A and AA), in
// the light and the dark theme (pwa.md: WCAG 2.2 AA, axe in the E2E).
for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`Accesibilidad de las pantallas de identidad (tema ${colorScheme === 'light' ? 'claro' : 'oscuro'})`, () => {
    test.use({ colorScheme });

    test('asistente de primer arranque', async ({ page }) => {
      // The first start is already done on this stack: the server status is replaced so the wizard can be shown.
      // On the first load of a new context the service worker does not control the page yet, so route() sees it.
      await page.context().route('**/api/setup/status', (route) => route.fulfill({ json: { setupRequired: true } }));
      await page.goto('/setup');
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Configura Device Cloud');
      await expectNoSeriousA11yViolations(page, '/setup');
    });

    test('inicio de sesión, vacío y con error', async ({ page }) => {
      await page.goto('/login');
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Iniciar sesión');
      await expectNoSeriousA11yViolations(page, '/login');

      await submitLogin(page, 'e2e-nadie-existe', 'Contrasena-incorrecta-2026');
      await expect(page.getByRole('alert')).toHaveText('Usuario o contraseña incorrectos');
      await expectNoSeriousA11yViolations(page, '/login con error');
    });

    test('invitación válida y enlace no válido', async ({ page }) => {
      const user = await createUser('user', 'e2e-a11y-inv');
      await page.goto(`/invitation#${invitationToken(user.invitationUrl)}`);
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Activa tu cuenta');
      await expectNoSeriousA11yViolations(page, '/invitation');

      await page.goto('/invitation');
      await expect(page.getByRole('alert')).toHaveText('El enlace no es válido o ha caducado');
      await expectNoSeriousA11yViolations(page, '/invitation no válida');
    });

    test('cuenta', async ({ page }) => {
      const user = await createActiveUser('user', 'e2e-a11y-cuenta');
      await login(page, user.userName, userPassword);
      await page.goto('/account');
      await expect(page.getByTestId('session').first()).toBeVisible();
      await expectNoSeriousA11yViolations(page, '/account');
    });

    test('administración', async ({ page }) => {
      await login(page, superadmin.userName, superadmin.password);
      await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Administración' }).click();
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Administración');
      await expectNoSeriousA11yViolations(page, '/admin');
    });

    // Issue 0036.
    test('administración de usuarios: lista, alta con enlace, detalle y confirmación', async ({ page }) => {
      const target = await createActiveUser('user', 'e2e-a11y-detalle');
      await createActiveUser('admin', 'e2e-a11y-lista');
      await login(page, superadmin.userName, superadmin.password);

      await page.goto('/admin/users');
      await expect(page.getByTestId('user-row').first()).toBeVisible();
      await expectNoSeriousA11yViolations(page, '/admin/users');

      await page.getByRole('link', { name: 'Nuevo usuario' }).click();
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Nuevo usuario');
      await expectNoSeriousA11yViolations(page, '/admin/users/new');

      await page.getByLabel('Nombre de usuario').fill(uniqueUserName('e2e-a11y-alta'));
      await page.getByLabel('Nombre visible').fill('Alta accesible');
      await page.getByRole('button', { name: 'Crear el usuario' }).click();
      const dialog = page.getByRole('dialog', { name: 'Invitación para Alta accesible' });
      await expect(dialog).toBeVisible();
      await expectNoSeriousA11yViolations(page, 'diálogo del enlace de invitación');
      await dialog.getByRole('button', { name: 'Cerrar' }).click();

      await page.goto(`/admin/users/${target.id}`);
      await expect(page.getByTestId('user-status')).toHaveText('Activo');
      await expectNoSeriousA11yViolations(page, '/admin/users/:id');

      await page.getByRole('button', { name: 'Desactivar' }).click();
      await expect(page.getByRole('alertdialog')).toBeVisible();
      await expectNoSeriousA11yViolations(page, 'diálogo de confirmación');
      await page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar' }).click();
    });
  });
}
