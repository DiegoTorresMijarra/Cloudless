import { test, expect } from '../support/fixtures';
import { serverUrl } from '../support/config';

test.describe('Humo de la PWA y el servidor', () => {
  test('la PWA carga sin errores de consola y el service worker queda registrado', async ({
    page,
    consoleErrors,
  }) => {
    await page.goto('/');
    await expect(page.locator('app-root')).toBeAttached();

    // The Angular service worker registers when the app is stable (registerWhenStable:30000).
    const scope = await page.evaluate(async () => {
      const registration = await navigator.serviceWorker.ready;
      return registration.scope;
    });
    expect(scope).toBe(new URL('/', page.url()).href);

    expect(consoleErrors).toEqual([]);
  });

  test('el servidor responde /health', async ({ request }) => {
    const response = await request.get(`${serverUrl}/health`);
    expect(response.status()).toBe(200);
  });
});
