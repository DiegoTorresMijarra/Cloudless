import { test, expect } from '../support/fixtures';
import { installationCodeFromLogs, setupRequired, superadmin } from '../support/identity';

// Issue 0035. Runs once, before every other spec (project "setup"): it leaves the superadmin the rest of the suite uses.
// The first start only exists on a freshly created stack; on a stack that already went through it, both tests are
// skipped with the reason (recreate it with ./stack.sh down && ./stack.sh up).
test.describe.configure({ mode: 'serial' });

test.describe('Primer arranque desde la PWA', () => {
  test.beforeEach(async () => {
    test.skip(!(await setupRequired()), 'El stack ya completó el primer arranque: recréalo con ./stack.sh down && ./stack.sh up');
  });

  async function fillWizard(page: import('@playwright/test').Page, code: string): Promise<void> {
    await page.getByLabel('Código de instalación').fill(code);
    await page.getByLabel('Nombre de usuario').fill(superadmin.userName);
    await page.getByLabel('Nombre visible').fill(superadmin.displayName);
    await page.getByLabel('Contraseña', { exact: true }).fill(superadmin.password);
    await page.getByLabel('Repite la contraseña').fill(superadmin.password);
    await page.getByRole('button', { name: 'Crear la cuenta' }).click();
  }

  test('un código de instalación incorrecto no crea ningún usuario', async ({ page }) => {
    const real = installationCodeFromLogs();
    const wrong = real.startsWith('0') ? '1111-1111-1111' : '0000-0000-0000';

    await page.goto('/');
    await expect(page).toHaveURL(/\/setup$/);
    await fillWizard(page, wrong);

    await expect(page.getByRole('alert')).toHaveText('El código de instalación no es válido');
    await expect(page).toHaveURL(/\/setup$/);
    expect(await setupRequired()).toBe(true);
  });

  test('el asistente lleva al login y después ya no es accesible', async ({ page }) => {
    await page.goto('/');
    await expect(page).toHaveURL(/\/setup$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Configura Device Cloud');
    await fillWizard(page, installationCodeFromLogs());

    await expect(page).toHaveURL(/\/login$/);
    await expect(page.getByRole('status')).toHaveText('La instalación está lista. Inicia sesión con tu cuenta.');
    expect(await setupRequired()).toBe(false);

    await page.goto('/setup');
    await expect(page).toHaveURL(/\/login$/);
    await expect(page.getByLabel('Código de instalación')).toHaveCount(0);
  });
});
