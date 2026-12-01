import { test, expect } from '../support/fixtures';

// pwa.md section 12: CSP of the PWA, served by the Host (server side of issue 0035, pending). Until then the policy is
// added here to the documents that nginx serves.
const pwaCsp =
  "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self'; " +
  "connect-src 'self'; font-src 'self'; object-src 'none'; frame-src 'self'; base-uri 'none'; form-action 'self'; " +
  "frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types angular angular#bundler";

test.describe('CSP de la PWA', () => {
  test('el index.html del build no tiene scripts en línea ni manejadores de eventos', async ({ request }) => {
    const html = await (await request.get('/')).text();
    const scripts = [...html.matchAll(/<script\b([^>]*)>([\s\S]*?)<\/script>/gi)];
    expect(scripts.length).toBeGreaterThan(0);
    for (const [, attributes, body] of scripts) {
      expect(attributes).toMatch(/\bsrc=/);
      expect(body.trim()).toBe('');
    }
    expect(html).not.toMatch(/\son[a-z]+\s*=/i);
  });

  test('la PWA carga en una ruta anidada con la CSP de pwa.md §12 y registra el service worker', async ({ page, consoleErrors }) => {
    test.fixme(
      true,
      "Contradicción pendiente del PM: con base-uri 'none' el navegador ignora <base href=\"/\"> y en /auth/callback pide " +
        "/auth/main-*.js (recibe index.html); con require-trusted-types-for 'script' y solo las políticas angular y " +
        'angular#bundler, navigator.serviceWorker.register() de @angular/service-worker exige un TrustedScriptURL y falla (NG05604).',
    );
    await page.route('**/*', async (route) => {
      if (route.request().resourceType() !== 'document') return route.continue();
      const response = await route.fetch();
      await route.fulfill({ response, headers: { ...response.headers(), 'content-security-policy': pwaCsp } });
    });

    await page.goto('/auth/callback');
    await expect(page.getByRole('alert')).toHaveText('No se pudo iniciar sesión. Vuelve a intentarlo.');
    const scope = await page.evaluate(async () => (await navigator.serviceWorker.ready).scope);
    expect(scope).toBe(new URL('/', page.url()).href);
    expect(consoleErrors).toEqual([]);
  });
});
