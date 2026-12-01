import { test, expect } from '../support/fixtures';
import { acceptInvitation, createUser, invitationToken, userPassword } from '../support/identity';
import { submitLogin } from '../support/pages';

// Issue 0035: /invitation with the token in the fragment (activation).
test.describe('Invitaciones', () => {
  test('el invitado fija su contraseña, ve la confirmación y puede iniciar sesión', async ({ page }) => {
    const user = await createUser('user', 'e2e-invitado');

    await page.goto(`/invitation#${invitationToken(user.invitationUrl)}`);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Activa tu cuenta');
    await expect(page.getByTestId('invitation-user')).toContainText(user.userName);
    // The token leaves the address bar as soon as it is read.
    await expect(page).toHaveURL(/\/invitation$/);

    await page.getByLabel('Contraseña nueva').fill(userPassword);
    await page.getByLabel('Repite la contraseña').fill(userPassword);
    await page.getByRole('button', { name: 'Guardar la contraseña' }).click();

    await expect(page.getByRole('status')).toHaveText('Tu cuenta está activa. Ya puedes iniciar sesión.');
    await page.getByRole('link', { name: 'Iniciar sesión' }).click();
    await expect(page).toHaveURL(/\/login$/);

    await submitLogin(page, user.userName, userPassword);
    await expect(page.getByTestId('user-display-name')).toHaveText(user.displayName);
  });

  test('un enlace usado muestra "El enlace no es válido o ha caducado" y no pide contraseña', async ({ page }) => {
    const user = await createUser('user', 'e2e-usado');
    await acceptInvitation(user.invitationUrl);

    await page.goto(`/invitation#${invitationToken(user.invitationUrl)}`);
    await expect(page.getByRole('alert')).toHaveText('El enlace no es válido o ha caducado');
    await expect(page.getByLabel('Contraseña nueva')).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Guardar la contraseña' })).toHaveCount(0);
  });

  test('un enlace desconocido o sin token muestra el mismo mensaje', async ({ page }) => {
    await page.goto('/invitation#AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA');
    await expect(page.getByRole('alert')).toHaveText('El enlace no es válido o ha caducado');
    await expect(page.getByLabel('Contraseña nueva')).toHaveCount(0);

    await page.goto('/invitation');
    await expect(page.getByRole('alert')).toHaveText('El enlace no es válido o ha caducado');
  });
});
