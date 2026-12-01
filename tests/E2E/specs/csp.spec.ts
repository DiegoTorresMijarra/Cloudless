import { test, expect } from '../support/fixtures';

// pwa.md section 12: CSP of the PWA (user decision, 2026-12-01: base-uri 'self' and the devicecloud-sw Trusted Types
// policy for the service worker registration). The Host will serve it (server side of 0035, pending); until then the
// nginx of this suite serves the same header with the documents of the PWA.
const pwaCsp =
  "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self'; " +
  "connect-src 'self'; font-src 'self'; object-src 'none'; frame-src 'self'; base-uri 'self'; form-action 'self'; " +
  "frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types angular angular#bundler devicecloud-sw";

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

  test('los documentos de la PWA llevan la CSP de pwa.md §12, también en las rutas de la SPA', async ({ request }) => {
    for (const path of ['/', '/index.html', '/login', '/auth/callback', '/account']) {
      const response = await request.get(path);
      expect(response.status(), path).toBe(200);
      expect(response.headers()['content-security-policy'], path).toBe(pwaCsp);
    }
  });

  test('la PWA carga en una ruta anidada con la CSP y registra el service worker', async ({ page, consoleErrors }) => {
    const violations: string[] = [];
    page.on('console', (message) => {
      if (/Content Security Policy|Trusted Type/i.test(message.text())) violations.push(message.text());
    });

    await page.goto('/auth/callback');
    await expect(page.getByRole('alert')).toHaveText('No se pudo iniciar sesión. Vuelve a intentarlo.');
    const registeredScope = () => page.evaluate(async () => (await navigator.serviceWorker.getRegistration())?.scope ?? null);
    await expect.poll(registeredScope, { timeout: 15_000 }).toBe(new URL('/', page.url()).href);
    expect(violations).toEqual([]);
    expect(consoleErrors).toEqual([]);
  });
});
