import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import type { Page } from '@playwright/test';
import { pwaUrl } from '../support/config';
import { test, expect } from '../support/fixtures';
import { watchInjection } from '../support/hostile';

// pwa.md section 12: CSP of the PWA (user decision, 2026-12-01: base-uri 'self' and the devicecloud-sw Trusted Types
// policy for the service worker registration). The Host serves it with every file of the PWA and with index.html as the
// fallback of the routes of the SPA (server side of 0035).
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

/** Serves the real index.html of the Host with an inline script added, with or without its CSP (issue 0175). */
async function injectInline(page: Page, keepCsp: boolean): Promise<void> {
  await page.route(`${pwaUrl}/login`, async (route) => {
    const response = await route.fetch();
    const headers = response.headers();
    if (!keepCsp) delete headers['content-security-policy'];
    const html = (await response.text()).replace('<head>', '<head><script>window.__inline = 1;</script>');
    await route.fulfill({ status: response.status(), headers, body: html });
  });
}

/** A page that tries to frame `url`. The frame-ancestors of the framed document decides. */
const framing = (url: string) => `<!doctype html><iframe src="${url}"></iframe>`;

/** Serves `body` on an origin of its own while `use` runs. */
async function withPage(body: string, use: (url: string) => Promise<void>): Promise<void> {
  const server = createServer((_, response) => response.writeHead(200, { 'content-type': 'text/html; charset=utf-8' }).end(body));
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  try {
    await use(`http://127.0.0.1:${(server.address() as AddressInfo).port}/`);
  } finally {
    server.closeAllConnections();
    await new Promise((resolve) => server.close(resolve));
  }
}

const inline = (page: Page) => page.evaluate(() => (window as unknown as { __inline?: number }).__inline ?? null);

test.describe('CSP real (0175)', () => {
  test.use({ serviceWorkers: 'block' });

  test('un script en línea inyectado en la PWA no se ejecuta', async ({ page, context }) => {
    const findings = await watchInjection(context);
    await injectInline(page, true);
    await page.goto('/login');
    await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible();
    expect(await inline(page)).toBeNull();
    await expect.poll(() => findings.filter((f) => f.startsWith('violation: script-src'))).not.toEqual([]);
  });

  test('control: sin la cabecera, el mismo script sí se ejecuta', async ({ page }) => {
    await injectInline(page, false);
    await page.goto('/login');
    await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible();
    expect(await inline(page)).toBe(1);
  });

  test('la PWA no se puede enmarcar desde su propio origen', async ({ page, context }) => {
    const findings = await watchInjection(context);
    await page.route(`${pwaUrl}/e2e-frame`, (route) => route.fulfill({ status: 200, contentType: 'text/html', body: framing(`${pwaUrl}/login`) }));
    await page.goto(`${pwaUrl}/e2e-frame`);
    await expect.poll(() => findings.filter((f) => /frame-ancestors/.test(f))).not.toEqual([]);
    await expect(page.frameLocator('iframe').getByRole('button', { name: 'Entrar' })).toHaveCount(0);
  });

  // A real server on another port: a page faked by `page.route` counts as public and Chromium blocks its frame of a
  // local address before frame-ancestors is even read.
  test('la PWA no se puede enmarcar desde otro origen', async ({ page, context }) => {
    const findings = await watchInjection(context);
    await withPage(framing(`${pwaUrl}/login`), async (other) => {
      await page.goto(other);
      await expect.poll(() => findings.filter((f) => /frame-ancestors/.test(f))).not.toEqual([]);
      await expect(page.frameLocator('iframe').getByRole('button', { name: 'Entrar' })).toHaveCount(0);
    });
  });

  test('control: desde esos orígenes, un documento sin frame-ancestors sí se enmarca', async ({ page }) => {
    await withPage('<button>Entrar</button>', async (framable) => {
      await withPage(framing(framable), async (other) => {
        await page.goto(other);
        await expect(page.frameLocator('iframe').getByRole('button', { name: 'Entrar' })).toHaveCount(1);
      });
    });
    await page.route(`${pwaUrl}/e2e-framable`, (route) => route.fulfill({ status: 200, contentType: 'text/html', body: '<button>Entrar</button>' }));
    await page.route(`${pwaUrl}/e2e-frame`, (route) => route.fulfill({ status: 200, contentType: 'text/html', body: framing(`${pwaUrl}/e2e-framable`) }));
    await page.goto(`${pwaUrl}/e2e-frame`);
    await expect(page.frameLocator('iframe').getByRole('button', { name: 'Entrar' })).toHaveCount(1);
  });
});
