import { expect, test } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';

/** Sample page of shared/ui, served by support/components-server.mjs (development and E2E builds only). */
const url = 'http://127.0.0.1:4300/dev/components';

test.describe('base de la interfaz @mobile', () => {
  for (const colorScheme of ['light', 'dark'] as const) {
    test.describe(colorScheme, () => {
      test.use({ colorScheme });

      test(`axe sin infracciones en tema ${colorScheme}, con la CSP de producción`, async ({ page }) => {
        const errors: string[] = [];
        page.on('console', (message) => message.type() === 'error' && errors.push(message.text()));
        await page.goto(url);
        await expect(page.getByRole('heading', { level: 1, name: 'Componentes', exact: true })).toBeVisible();
        const background = await page.locator('body').evaluate((body) => getComputedStyle(body).backgroundColor);
        const lightness = Number(/oklch\(([\d.]+)/.exec(background)?.[1] ?? Number.NaN);
        expect(lightness > 0.5, `fondo ${background}`).toBe(colorScheme === 'light');
        await expectNoA11yViolations(page, 'componentes');

        await page.getByRole('button', { name: 'Acciones', exact: true }).click();
        await expect(page.getByRole('menu')).toBeVisible();
        await expectNoA11yViolations(page, 'menú');
        await page.keyboard.press('Escape');

        await page.getByRole('button', { name: 'Borrar', exact: true }).click();
        await expect(page.getByRole('alertdialog')).toBeVisible();
        await expectNoA11yViolations(page, 'confirmación');
        expect(errors).toEqual([]);
      });
    });
  }

  test('diálogo accesible con teclado', async ({ page }) => {
    await page.goto(url);
    const opener = page.getByRole('button', { name: 'Borrar', exact: true });
    await opener.focus();
    await page.keyboard.press('Enter');
    const dialog = page.getByRole('alertdialog');
    await expect(dialog).toBeVisible();
    for (let i = 0; i < 5; i++) {
      await page.keyboard.press('Tab');
      await expect(dialog.locator(':focus')).toHaveCount(1);
    }
    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    await expect(opener).toBeFocused();
  });

  test('las listas largas solo pintan las filas visibles', async ({ page }) => {
    await page.goto(url);
    const table = page.getByRole('table', { name: 'Tabla de ejemplo', exact: true });
    await expect(table).toHaveAttribute('aria-rowcount', '1001');
    await expect(table.getByRole('row').nth(1)).toContainText('Elemento 1');
    expect(await table.getByRole('row').count()).toBeLessThan(100);
  });

  test('objetivos táctiles de 44 px en móvil', async ({ page, isMobile }) => {
    test.skip(!isMobile, 'solo en el proyecto móvil');
    await page.goto(url);
    const buttons = page.getByRole('button');
    await expect(buttons.first()).toBeVisible();
    for (const button of await buttons.all()) {
      const box = await button.boundingBox();
      expect(Math.min(box?.width ?? 0, box?.height ?? 0), await button.innerText()).toBeGreaterThanOrEqual(44);
    }
  });
});
