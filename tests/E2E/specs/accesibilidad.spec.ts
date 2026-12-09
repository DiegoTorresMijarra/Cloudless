import { test, expect } from '../support/fixtures';
import { expectNoSeriousA11yViolations } from '../support/axe';
import { addGroupMember, assignUserToAdmin, createGroup, uniqueName } from '../support/authorization';
import { breakDevice, linkDevice } from '../support/devices';
import { accessTokenFor, createActiveUser, createUser, invitationToken, superadmin, uniqueUserName, userPassword } from '../support/identity';
import { login, submitLogin } from '../support/pages';
import { personalRootNodeId } from '../support/storage';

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

    // Issue 0037.
    test('Dispositivos: lista con uno pendiente de revincular, código y aviso', async ({ page }) => {
      const user = await createActiveUser('user', 'e2e-a11y-disp');
      const bearer = await accessTokenFor(user.userName, userPassword);
      await breakDevice(await linkDevice(bearer, 'Portátil'));
      await linkDevice(bearer, 'Móvil', 'android');
      await login(page, user.userName, userPassword);

      await page.goto('/devices');
      await expect(page.getByTestId('relink-warning')).toBeVisible();
      await expectNoSeriousA11yViolations(page, '/devices');

      await page.getByRole('button', { name: 'Vincular dispositivo' }).click();
      await expect(page.getByRole('alertdialog')).toBeVisible();
      await expectNoSeriousA11yViolations(page, 'aviso de Dispositivos pendientes de revincular');
      await page.getByRole('alertdialog').getByRole('button', { name: 'Generar un código nuevo' }).click();
      await expect(page.getByTestId('link-code')).toBeVisible();
      await expectNoSeriousA11yViolations(page, '/devices con el código');

      await page.getByTestId('device-row').filter({ hasText: 'Móvil' }).getByRole('button', { name: 'Renombrar' }).click();
      await expectNoSeriousA11yViolations(page, '/devices renombrando');
      await page.getByRole('button', { name: 'Cancelar' }).click();

      // Issue 0135.
      await page.getByTestId('device-row').filter({ hasText: 'Móvil' }).getByRole('button', { name: 'Este equipo no llegó a conectarse' }).click();
      await expect(page.getByRole('alertdialog')).toBeVisible();
      await expectNoSeriousA11yViolations(page, 'confirmación de «Este equipo no llegó a conectarse»');
      await page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar' }).click();
    });

    test('Tokens: formulario con errores y diálogo del secreto', async ({ page }) => {
      const user = await createActiveUser('user', 'e2e-a11y-tokens');
      const node = await personalRootNodeId(user.userName);
      await login(page, user.userName, userPassword);
      await page.goto('/tokens');
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Tokens');
      await expectNoSeriousA11yViolations(page, '/tokens');

      await page.getByRole('button', { name: 'Emitir el Token' }).click();
      await expect(page.locator('#token-name-error')).toBeVisible();
      await expectNoSeriousA11yViolations(page, '/tokens con errores');

      await page.getByLabel('Nombre', { exact: true }).fill('Accesible');
      await page.getByLabel('Leer (read)').check();
      await page.getByLabel('Identificadores de Nodo').fill(node);
      await page.getByRole('button', { name: 'Emitir el Token' }).click();
      await expect(page.getByRole('dialog')).toBeVisible();
      await expectNoSeriousA11yViolations(page, 'diálogo del Token');
      await page.getByRole('dialog').getByRole('button', { name: 'Cerrar' }).click();
      await expect(page.getByTestId('token-row')).toHaveCount(1);
      await expectNoSeriousA11yViolations(page, '/tokens con un Token');
    });

    test('Dispositivos y Tokens de un usuario, vista de administración', async ({ page }) => {
      const target = await createActiveUser('user', 'e2e-a11y-ajeno');
      await linkDevice(await accessTokenFor(target.userName, userPassword), 'Portátil');
      await login(page, superadmin.userName, superadmin.password);
      await page.goto(`/admin/users/${target.id}/devices`);
      await expect(page.getByTestId('device-row')).toHaveCount(1);
      await expectNoSeriousA11yViolations(page, '/admin/users/:id/devices');
      await page.goto(`/admin/users/${target.id}/tokens`);
      await expect(page.getByTestId('tokens-empty')).toBeVisible();
      await expectNoSeriousA11yViolations(page, '/admin/users/:id/tokens');
    });

    test('grupos y asignaciones de admin, vista del superadmin', async ({ page }) => {
      const marta = await createActiveUser('admin', 'e2e-a11y-marta');
      const pablo = await createActiveUser('user', 'e2e-a11y-pablo');
      const root = await accessTokenFor(superadmin.userName, superadmin.password);
      await assignUserToAdmin(root, marta.id, pablo.id);
      const group = await createGroup(root, uniqueName('A11y'));
      await addGroupMember(root, group.id, pablo.id);
      await login(page, superadmin.userName, superadmin.password);
      await page.goto('/admin/groups');
      await expect(page.getByTestId('group-row')).not.toHaveCount(0);
      await expectNoSeriousA11yViolations(page, '/admin/groups');
      await page.goto(`/admin/groups/${group.id}`);
      await expect(page.getByTestId('group-member')).toHaveCount(1);
      await expectNoSeriousA11yViolations(page, '/admin/groups/:id');
      await page.getByRole('button', { name: 'Eliminar grupo' }).click();
      await expect(page.getByRole('alertdialog')).toBeVisible();
      await expectNoSeriousA11yViolations(page, '/admin/groups/:id con confirmación');
      await page.getByRole('button', { name: 'Cancelar' }).click();
      await page.goto(`/admin/users/${marta.id}`);
      await expect(page.getByTestId('assigned-user')).toHaveCount(1);
      await expectNoSeriousA11yViolations(page, '/admin/users/:id con asignaciones');
    });

    test('Mis asignaciones, vista del admin', async ({ page }) => {
      const marta = await createActiveUser('admin', 'e2e-a11y-marta');
      const pablo = await createActiveUser('user', 'e2e-a11y-pablo');
      await assignUserToAdmin(await accessTokenFor(superadmin.userName, superadmin.password), marta.id, pablo.id);
      await login(page, marta.userName, userPassword);
      await page.goto('/admin/assignments');
      await expect(page.getByTestId('assigned-user')).toHaveCount(1);
      await expectNoSeriousA11yViolations(page, '/admin/assignments');
    });
  });
}
