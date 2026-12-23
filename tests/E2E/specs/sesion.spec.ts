import { test, expect } from '../support/fixtures';
import { createActiveUser, userPassword, type CreatedUser } from '../support/identity';
import { submitLogin } from '../support/pages';

// Issue 0035: login with Authorization Code + PKCE, logout and wrong credentials.
test.describe('Inicio y cierre de sesión', () => {
  let user: CreatedUser;

  test.beforeAll(async () => {
    user = await createActiveUser('user', 'e2e-sesion');
  });

  test('el usuario ve su nombre al entrar; al salir vuelve a /login y "atrás" no muestra datos', async ({ page, consoleErrors }) => {
    await page.goto('/login');
    await submitLogin(page, user.userName, userPassword);

    await expect(page).toHaveURL(/\/files$/);
    await expect(page.getByTestId('user-display-name')).toHaveText(user.displayName);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Archivos');
    await expect(page.getByTestId('user-display-name')).toHaveText(user.displayName);

    await page.getByRole('button', { name: 'Cerrar sesión' }).click();
    await expect(page).toHaveURL(/\/login$/);
    await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible();

    await page.goBack();
    await expect(page).toHaveURL(/\/login$/);
    await expect(page.getByText(user.displayName)).toHaveCount(0);
    await expect(page.getByTestId('user-display-name')).toHaveCount(0);

    // The browser keeps no session: a reload stays on /login.
    await page.goto('/');
    await expect(page).toHaveURL(/\/login$/);

    // Expected 401s of the requests made after the logout are the only console errors allowed.
    expect(consoleErrors.filter((e) => !/401/.test(e))).toEqual([]);
  });

  test('una contraseña incorrecta muestra "Usuario o contraseña incorrectos"', async ({ page }) => {
    await page.goto('/login');
    await submitLogin(page, user.userName, `${userPassword}-mal`);

    await expect(page.getByRole('alert')).toHaveText('Usuario o contraseña incorrectos');
    await expect(page).toHaveURL(/\/login$/);
    // The password is cleared; the user name stays so the user can try again.
    await expect(page.getByLabel('Contraseña', { exact: true })).toHaveValue('');
  });

  test('un usuario inexistente recibe el mismo mensaje', async ({ page }) => {
    await page.goto('/login');
    await submitLogin(page, `${user.userName}-no-existe`, userPassword);
    await expect(page.getByRole('alert')).toHaveText('Usuario o contraseña incorrectos');
  });
});
