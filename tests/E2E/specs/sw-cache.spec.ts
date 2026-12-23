import type { Page } from '@playwright/test';
import { expect, test } from '../support/fixtures';
import { watchInjection } from '../support/hostile';
import { superadmin } from '../support/identity';
import { login } from '../support/pages';
import { buildWorld, tour } from '../support/screen-tour';

const cachedPaths = (page: Page) =>
  page.evaluate(async () => {
    const paths: string[] = [];
    for (const name of await caches.keys())
      for (const request of await (await caches.open(name)).keys()) paths.push(new URL(request.url).pathname);
    return paths;
  });
const dataPaths = async (page: Page) => (await cachedPaths(page)).filter((p) => /^\/(api|uploads|connect)(\/|$)/.test(p));

test('el service worker no guarda datos de la API', async ({ page }) => {
  test.setTimeout(90_000);
  await login(page, superadmin.userName, superadmin.password);
  for (const name of ['Dispositivos', 'Cuenta']) {
    await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name, exact: true }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(name === 'Cuenta' ? 'Tu cuenta' : name);
  }
  // Registration waits until the app is stable (at most 30 s).
  await page.evaluate(() => navigator.serviceWorker.ready.then(() => true));
  await page.reload();

  await expect.poll(async () => (await cachedPaths(page)).some((p) => p.endsWith('.js')), { timeout: 45_000 }).toBe(true);
  expect(await dataPaths(page)).toEqual([]);
});

// Issue 0175: the same after every screen of E5, and nothing of the session is left to go back to.
test('tras recorrer todas las pantallas no hay datos en caché y «atrás» tras salir no los enseña', async ({ page, context }) => {
  test.setTimeout(360_000);
  const findings = await watchInjection(context);
  // The whole walk happens under the control of the service worker.
  await page.goto('/login');
  await page.evaluate(() => navigator.serviceWorker.ready.then(() => true));
  await page.reload();
  await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true);
  const world = await buildWorld(page, 'Privado');
  await tour(page, world, findings);
  // The tour ends on «Compartido conmigo», with a shared folder on screen.
  const data = page.locator('body').getByText(world.tag);
  await expect(data.first()).toBeVisible();
  expect(await page.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true);
  await expect.poll(async () => (await cachedPaths(page)).some((p) => p.endsWith('.js')), { timeout: 45_000 }).toBe(true);

  // Control: an entry of the API in a cache is what the check reports.
  await page.evaluate(async () => (await caches.open('e2e-control')).put('/api/e2e-control', new Response('{}')));
  expect(await dataPaths(page)).toEqual(['/api/e2e-control']);
  await page.evaluate(() => caches.delete('e2e-control'));
  expect(await dataPaths(page)).toEqual([]);

  // Screens of the session in the history; going back shows their data while signed in (control).
  const nav = page.getByRole('navigation', { name: 'Principal' });
  await nav.getByRole('link', { name: 'Cuenta', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Tu cuenta');
  await page.goBack();
  await expect(data.first()).toBeVisible();

  await page.getByRole('banner').getByRole('button', { name: 'Cerrar sesión', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible();
  expect(await dataPaths(page)).toEqual([]);
  for (let step = 1; step <= 4; step++) {
    await page.goBack();
    await expect(page.getByRole('button', { name: 'Entrar' }), `back ${step}`).toBeVisible();
    await expect(data, `back ${step}`).toHaveCount(0);
  }
});
