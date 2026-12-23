import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { expectNoA11yViolations } from '../support/axe';
import { assignUserToAdmin } from '../support/authorization';
import { pwaUrl } from '../support/config';
import { acceptInvitation, accessTokenFor, createActiveUser, superadmin, userPassword, type CreatedUser } from '../support/identity';
import { login } from '../support/pages';

// Issue 0172 (Q62): notice of a password reset by an admin and «Actividad de seguridad» in «Mi cuenta».
const newPassword = 'Otra-grapa-de-bateria-2026';
const dialog = (page: Page) => page.getByRole('alertdialog', { name: 'Aviso de seguridad', exact: true });
const acknowledgeButton = (page: Page) => dialog(page).getByRole('button', { name: 'Entendido', exact: true });

/** E1 flow: marta (admin) resets the password of pablo, who accepts the link with {@link newPassword}. */
async function resetByAdmin(): Promise<{ marta: CreatedUser; pablo: CreatedUser }> {
  const marta = await createActiveUser('admin', 'marta');
  const pablo = await createActiveUser('user', 'pablo');
  await assignUserToAdmin(await accessTokenFor(superadmin.userName, superadmin.password), marta.id, pablo.id);
  const response = await fetch(`${pwaUrl}/api/admin/users/${pablo.id}/password-reset`, {
    method: 'POST',
    headers: { authorization: `Bearer ${await accessTokenFor(marta.userName, userPassword)}` },
  });
  if (response.status !== 201) throw new Error(`password-reset answered ${response.status}: ${await response.text()}`);
  await acceptInvitation(((await response.json()) as { resetUrl: string }).resetUrl, newPassword);
  return { marta, pablo };
}

async function pendingNotices(user: CreatedUser): Promise<{ id: string }[]> {
  const response = await fetch(`${pwaUrl}/api/me/security-notices`, {
    headers: { authorization: `Bearer ${await accessTokenFor(user.userName, newPassword)}` },
  });
  if (!response.ok) throw new Error(`GET /api/me/security-notices answered ${response.status}`);
  return (await response.json()) as { id: string }[];
}

test.describe('Aviso de restablecimiento de contraseña @mobile', () => {
  test('aviso tras el restablecimiento: no se cierra sin «Entendido» y después no vuelve', async ({ page }) => {
    const { marta, pablo } = await resetByAdmin();
    await login(page, pablo.userName, newPassword);

    await expect(dialog(page)).toContainText(`Tu contraseña la restableció ${marta.displayName} (${marta.userName}) el `);
    await expect(dialog(page)).toContainText(String(new Date().getFullYear()));
    await page.keyboard.press('Escape');
    await page.mouse.click(5, 5);
    await expect(dialog(page)).toBeVisible();

    // The session is restored on reload and the notice is still unread.
    await page.reload();
    await expect(dialog(page)).toContainText(marta.userName);
    await acknowledgeButton(page).click();
    await expect(dialog(page)).toHaveCount(0);

    await page.getByRole('button', { name: 'Cerrar sesión' }).click();
    await expect(page).toHaveURL(/\/login$/);
    const asked = page.waitForResponse((r) => r.url().endsWith('/api/me/security-notices'));
    await login(page, pablo.userName, newPassword);
    expect(await (await asked).json()).toEqual([]);
    await expect(dialog(page)).toHaveCount(0);
  });

  test('actividad de seguridad: /account muestra el restablecimiento y cuándo se leyó', async ({ page }) => {
    const { marta, pablo } = await resetByAdmin();
    await login(page, pablo.userName, newPassword);
    await acknowledgeButton(page).click();
    await expect(dialog(page)).toHaveCount(0);

    await page.goto('/account');
    const section = page.getByRole('region', { name: 'Actividad de seguridad', exact: true });
    await expect(section.getByTestId('security-reset')).toHaveCount(1);
    await expect(section.getByTestId('security-reset')).toContainText(`La restableció ${marta.displayName} (${marta.userName}) el `);
    await expect(section.getByTestId('security-reset')).toContainText('Marcado como leído el ');
    await expect(section).toContainText('Último cambio de tu contraseña: ');
    await expectNoA11yViolations(page, 'account-security-activity');
    await page.emulateMedia({ colorScheme: 'dark' });
    await expectNoA11yViolations(page, 'account-security-activity-dark');
  });

  test('el enlace lleva a cambiar la contraseña sin marcar el aviso como leído', async ({ page }) => {
    const { pablo } = await resetByAdmin();
    await login(page, pablo.userName, newPassword);
    await dialog(page).getByRole('link', { name: 'Cambiar la contraseña', exact: true }).click();

    await expect(dialog(page)).toHaveCount(0);
    await expect(page).toHaveURL(/\/account$/);
    await expect(page.getByLabel('Contraseña actual', { exact: true })).toBeFocused();
    await expect(page.getByTestId('security-reset')).toContainText('Sin marcar como leído');
    expect(await pendingNotices(pablo)).toHaveLength(1);
  });

  test('permiso denegado: el aviso de otra persona no se puede marcar', async () => {
    const { pablo } = await resetByAdmin();
    const lucia = await createActiveUser('user', 'lucia');
    const [notice] = await pendingNotices(pablo);

    const response = await fetch(`${pwaUrl}/api/me/security-notices/${notice.id}/acknowledge`, {
      method: 'POST',
      headers: { authorization: `Bearer ${await accessTokenFor(lucia.userName, userPassword)}` },
    });

    expect(response.status).toBe(404);
    expect(((await response.json()) as { code: string }).code).toBe('notice_not_found');
    expect(await pendingNotices(pablo)).toHaveLength(1);
  });

  test('accesibilidad del diálogo: foco en el texto, teclado y axe', async ({ page }) => {
    const { pablo } = await resetByAdmin();
    await login(page, pablo.userName, newPassword);

    await expect(dialog(page).locator('#security-notice-text')).toBeFocused();
    await expectNoA11yViolations(page, 'security-notice');
    await page.emulateMedia({ colorScheme: 'dark' });
    await expectNoA11yViolations(page, 'security-notice-dark');
    await page.keyboard.press('Tab');
    await expect(dialog(page).getByRole('link', { name: 'Cambiar la contraseña', exact: true })).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(acknowledgeButton(page)).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(dialog(page)).toHaveCount(0);
    await expect(page.locator('main')).toBeFocused();
  });
});

test.describe('Aviso de restablecimiento: error al marcar @mobile', () => {
  test.use({ serviceWorkers: 'block' });

  test('el diálogo sigue abierto con el error', async ({ page }) => {
    const { pablo } = await resetByAdmin();
    await page.route('**/api/me/security-notices/*/acknowledge', (route) =>
      route.fulfill({ status: 503, headers: { 'retry-after': '120' } }),
    );
    await login(page, pablo.userName, newPassword);
    await acknowledgeButton(page).click();

    await expect(dialog(page).getByRole('alert')).toHaveText('No se pudo guardar; inténtalo otra vez');
    await expect(dialog(page)).toBeVisible();

    await page.unroute('**/api/me/security-notices/*/acknowledge');
    await acknowledgeButton(page).click();
    await expect(dialog(page)).toHaveCount(0);
  });
});
