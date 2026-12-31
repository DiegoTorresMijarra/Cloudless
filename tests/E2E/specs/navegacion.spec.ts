import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { expectNoA11yViolations } from '../support/axe';
import { createActiveUser, superadmin, userPassword } from '../support/identity';
import { login } from '../support/pages';

// Issue 0153: navigation by role (sidebar on wide screens, bottom bar on phones) and the "Sin conexión" band.
const nav = (page: Page) => page.getByRole('navigation', { name: 'Principal' });
const installationEntries = ['Ajustes', 'Salud', 'Clientes OAuth'];

test.describe('Navegación por rol @mobile', () => {
  test('menú del superadmin en escritorio', async ({ page, isMobile }) => {
    test.skip(isMobile, 'La barra lateral es de pantallas anchas');
    await login(page, superadmin.userName, superadmin.password);
    await expect(page).toHaveURL(/\/files$/);
    await expect(nav(page).getByRole('link')).toHaveText([
      'Archivos', 'Dispositivos', 'Aprobaciones', 'Cuenta', 'Tokens', 'Administración',
      'Usuarios', 'Grupos', 'Espacios', 'Cuotas', 'Auditoría', 'Ajustes', 'Salud', 'Clientes OAuth',
    ]);
    await nav(page).getByRole('link', { name: 'Ajustes', exact: true }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Ajustes');
  });

  test('menú de un admin en el móvil', async ({ page, isMobile }) => {
    test.skip(!isMobile, 'La barra inferior es del móvil');
    const marta = await createActiveUser('admin', 'marta');
    await login(page, marta.userName, userPassword);
    await expect(nav(page).getByRole('link')).toHaveText(['Archivos', 'Dispositivos', 'Aprobaciones', 'Cuenta', 'Administración']);

    const bar = (await nav(page).boundingBox())!;
    const viewport = page.viewportSize()!;
    expect(bar.y + bar.height).toBeCloseTo(viewport.height, 0);
    for (const link of await nav(page).getByRole('link').all()) {
      const box = (await link.boundingBox())!;
      expect(Math.min(box.width, box.height)).toBeGreaterThanOrEqual(44);
    }

    await nav(page).getByRole('link', { name: 'Administración' }).click();
    const main = page.getByRole('main');
    await expect(main.getByRole('link', { name: 'Auditoría', exact: true })).toBeVisible();
    for (const entry of installationEntries) await expect(main.getByRole('link', { name: entry, exact: true })).toHaveCount(0);
  });

  test('un user que navega a /admin/settings vuelve a /files con el aviso', async ({ page }) => {
    const pablo = await createActiveUser('user', 'pablo');
    await login(page, pablo.userName, userPassword);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Archivos');
    await page.goto('/admin/settings');
    await expect(page).toHaveURL(/\/files$/);
    await expect(page.locator('dc-notice').getByText('No tienes permiso para ver esta página')).toBeVisible();
  });

  test('sin conexión aparece la banda y al volver desaparece', async ({ page, context }) => {
    test.setTimeout(90_000);
    await login(page, superadmin.userName, superadmin.password);
    await waitForAppShell(page);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Archivos');
    const band = page.getByTestId('offline-band');
    await expect(band).toHaveCount(0);

    await context.setOffline(true);
    await nav(page).getByRole('link', { name: 'Dispositivos', exact: true }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Dispositivos');
    await expect(band).toHaveText('Sin conexión');
    await expect(page.getByRole('main').getByRole('button').first()).toBeDisabled();

    await context.setOffline(false);
    await expect(band).toHaveCount(0);
    await expect(page.getByRole('main').getByRole('button').first()).toBeEnabled();
  });

  for (const colorScheme of ['light', 'dark'] as const) {
    test.describe(`tema ${colorScheme}`, () => {
      test.use({ colorScheme });

      test('toda la navegación es alcanzable con el teclado, con foco visible y sin infracciones de axe', async ({ page }) => {
        await login(page, superadmin.userName, superadmin.password);
        await expect(page.getByRole('heading', { level: 1 })).toHaveText('Archivos');
        const expected = await nav(page).getByRole('link').allInnerTexts();
        expect(expected.length).toBeGreaterThanOrEqual(4);

        const reached: string[] = [];
        for (let i = 0; i < 40 && reached.length < expected.length; i++) {
          await page.keyboard.press('Tab');
          const focused = await page.evaluate(() => {
            const element = document.activeElement as HTMLElement;
            return { inNav: !!element.closest('nav'), name: element.innerText.trim(), outline: getComputedStyle(element).outlineStyle };
          });
          if (!focused.inNav) continue;
          expect(focused.outline, `foco visible en ${focused.name}`).not.toBe('none');
          reached.push(focused.name);
        }
        expect(reached).toEqual(expected);
        await expectNoA11yViolations(page, `navegación (${colorScheme})`);

        await nav(page).getByRole('link', { name: 'Administración' }).click();
        await expect(page.getByRole('heading', { level: 1 })).toHaveText('Administración');
        await expectNoA11yViolations(page, `/admin (${colorScheme})`);
      });
    });
  }
});

/** Waits until the service worker controls the page and has every file of the application shell cached. */
async function waitForAppShell(page: Page): Promise<void> {
  // Registration waits until the app is stable (at most 30 s).
  await page.evaluate(() => navigator.serviceWorker.ready.then(() => true));
  await page.reload();
  await expect
    .poll(
      () =>
        page.evaluate(async () => {
          const manifest = await (await fetch('/ngsw.json', { cache: 'no-store' })).json();
          const cached = new Set<string>();
          for (const name of await caches.keys())
            for (const request of await (await caches.open(name)).keys()) cached.add(new URL(request.url).pathname);
          const urls: string[] = manifest.assetGroups.find((group: { name: string }) => group.name === 'app').urls;
          return !!navigator.serviceWorker.controller && urls.every((url) => cached.has(url));
        }),
      { timeout: 45_000 },
    )
    .toBe(true);
}
