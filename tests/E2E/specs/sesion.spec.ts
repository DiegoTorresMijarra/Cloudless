import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, uniqueUserName, userPassword, type CreatedUser } from '../support/identity';
import { createFolder } from '../support/nodes';
import { login, submitLogin } from '../support/pages';
import { personalRootNodeId } from '../support/storage';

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

// Issue 0153: whatever a dialog shows belongs to the session, also when the session ends in another tab.
test.describe('Fin de la Sesión con un diálogo abierto', () => {
  async function signOutInAnotherTab(page: Page): Promise<void> {
    const other = await page.context().newPage();
    await other.goto('/files');
    await other.getByRole('button', { name: 'Cerrar sesión', exact: true }).click();
    await expect(other).toHaveURL(/\/login$/);
  }

  test('«Compartir» se cierra y queda /login, sin nada encima', async ({ page }) => {
    const owner = await createActiveUser('user', 'e2e-sesion-dialogo');
    const token = await accessTokenFor(owner.userName, userPassword);
    const folder = await createFolder(token, await personalRootNodeId(owner.userName), 'Fotos');
    await login(page, owner.userName, userPassword);
    await page.goto(`/files/${folder}`);
    await page.getByRole('main').getByRole('button', { name: 'Compartir', exact: true }).click();
    const panel = page.getByRole('dialog', { name: 'Compartir Fotos', exact: true });
    await expect(panel.getByRole('heading', { name: 'Permisos de esta carpeta', exact: true })).toBeVisible();

    await signOutInAnotherTab(page);

    await expect(page).toHaveURL(/\/login$/);
    await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible();
    await expect(page.getByRole('dialog')).toHaveCount(0);
  });

  test('el enlace de un solo uso, que no se cierra con Escape, tampoco queda a la vista', async ({ page }) => {
    await login(page, superadmin.userName, superadmin.password);
    await page.goto('/admin/users/new');
    await page.getByLabel('Nombre de usuario').fill(uniqueUserName('e2e-sesion-enlace'));
    await page.getByLabel('Nombre visible').fill('Enlace secreto');
    await page.getByRole('button', { name: 'Crear el usuario', exact: true }).click();
    const invitation = page.getByRole('dialog', { name: 'Invitación para Enlace secreto', exact: true });
    await expect(invitation).toBeVisible();

    await signOutInAnotherTab(page);

    await expect(page).toHaveURL(/\/login$/);
    await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible();
    await expect(page.getByRole('dialog')).toHaveCount(0);
  });
});
