import { expect } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { APP, SERVER, config, launch, skipWithoutBundle, test } from './fake-shell';

skipWithoutBundle();

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`app Android, tema ${colorScheme} (issue 0244)`, () => {
    test.use({ colorScheme });

    test('sin servidor configurado solo se muestra la pantalla de conexión, y lo guarda con el puente', async ({ page }) => {
      const { calls, requests } = await launch(page, { config: config([]) });
      await page.goto(`${APP}/files`);
      await expect(page.getByRole('heading', { name: 'Conectar con tu servidor', exact: true })).toBeVisible();
      await expectNoA11yViolations(page, 'conexión con el servidor');
      expect(requests).toEqual([]);

      await page.getByRole('textbox', { name: 'Dirección principal', exact: true }).fill(SERVER);
      await page.getByRole('button', { name: 'Conectar', exact: true }).click();
      await expect.poll(() => calls.find((c) => c.method === 'configureServer')?.options).toEqual({ url: SERVER });
    });

    test('sin el puente del WebView se pide actualizarlo', async ({ page }) => {
      await launch(page, { failure: 'bridge_unsupported' });
      await page.goto(APP);
      await expect(page.getByText('Actualiza «Android System WebView»')).toBeVisible();
      await expectNoA11yViolations(page, 'WebView sin puente');
    });
  });
}

test('las llamadas van al servidor configurado y sin ngsw-bypass como cabecera', async ({ page }) => {
  const { requests } = await launch(page, { config: config([SERVER]) });
  await page.goto(`${APP}/login`);
  await expect.poll(() => requests.map((r) => new URL(r.url).pathname)).toContain('/api/setup/status');
  expect(requests.filter((r) => 'ngsw-bypass' in r.headers)).toEqual([]);
});

test('recargar en una ruta anidada vuelve a arrancar la app', async ({ page }) => {
  await launch(page, { config: config([]) });
  await page.goto(`${APP}/setup/server`);
  const heading = page.getByRole('heading', { name: 'Conectar con tu servidor', exact: true });
  await expect(heading).toBeVisible();
  await page.reload();
  await expect(heading).toBeVisible();
  await expect(page).toHaveURL(`${APP}/setup/server`);
});
