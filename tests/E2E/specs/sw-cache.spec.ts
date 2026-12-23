import { expect, test } from '../support/fixtures';
import { login } from '../support/pages';
import { superadmin } from '../support/test-data';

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

  const cachedPaths = () =>
    page.evaluate(async () => {
      const paths: string[] = [];
      for (const name of await caches.keys())
        for (const request of await (await caches.open(name)).keys()) paths.push(new URL(request.url).pathname);
      return paths;
    });
  await expect.poll(async () => (await cachedPaths()).some((p) => p.endsWith('.js')), { timeout: 45_000 }).toBe(true);
  expect((await cachedPaths()).filter((p) => /^\/(api|uploads|connect)(\/|$)/.test(p))).toEqual([]);
});
