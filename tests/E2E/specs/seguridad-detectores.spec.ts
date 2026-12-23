import type { Page } from '@playwright/test';
import { pwaUrl } from '../support/config';
import { expect, test } from '../support/fixtures';
import { expectLiteral, expectNoInjection, payloads, watchInjection } from '../support/hostile';
import { hostileFiles } from '../support/hostile-content';

/**
 * Controls of issue 0175: each detector of the security specs fires when what it watches does happen. Without them those
 * specs could pass on nothing.
 */
test.use({ serviceWorkers: 'block' });

const control = `${pwaUrl}/e2e-control`;

/** A page of the PWA origin without any protective header, as a server with a hole would serve it. */
async function unprotected(page: Page, body: string | Buffer, contentType = 'text/html; charset=utf-8'): Promise<void> {
  await page.context().route(control, (route) => route.fulfill({ status: 200, contentType, body }));
}

const failure = async (assertion: Promise<void>): Promise<string> =>
  assertion.then(
    () => 'passed',
    () => 'failed',
  );

test.describe('controles de los detectores (0175)', () => {
  for (const payload of payloads.filter((p) => p.key !== 'template')) {
    test(`${payload.key}: interpretado como marcado abre un diálogo y deja un elemento`, async ({ page, context }) => {
      const findings = await watchInjection(context);
      await unprotected(page, `<!doctype html><h1>${payload.value}</h1>`);
      await page.goto(control);
      await expect.poll(() => findings).toContain('dialog: alert 1');
      await expect(page.locator('img[src="x"], svg[onload]')).toHaveCount(1);
      // The text is not there to be read either: expectLiteral fails on it.
      expect(await failure(expect(page.getByRole('heading')).toContainText(payload.value, { timeout: 1000 }))).toBe('failed');
      expect(await failure(expectNoInjection(page, findings, 'control'))).toBe('failed');
    });
  }

  test('expectLiteral pasa con el texto escapado y sin ejecutar nada', async ({ page, context }) => {
    const findings = await watchInjection(context);
    const text = payloads[0].value;
    await unprotected(page, `<!doctype html><h1>&lt;img src=x onerror=alert(1)&gt;</h1>`);
    await page.goto(control);
    await expectLiteral(page, findings, 'control', page.getByRole('heading'), text);
  });

  test('en la PWA, escribir HTML como texto es una violación de Trusted Types que se recoge', async ({ page, context }) => {
    const findings = await watchInjection(context);
    await page.goto('/login');
    await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible();
    expect(findings).toEqual([]);
    const thrown = await page.evaluate((markup) => {
      try {
        document.body.insertAdjacentHTML('beforeend', markup);
        return false;
      } catch {
        return true;
      }
    }, payloads[0].value);
    expect(thrown, 'Trusted Types refuses the string').toBe(true);
    await expect.poll(() => findings.filter((f) => f.startsWith('violation: require-trusted-types-for'))).not.toEqual([]);
    await expect.poll(() => findings.filter((f) => f.startsWith('console:'))).not.toEqual([]);
  });

  test('un error sin capturar se recoge', async ({ page, context }) => {
    const findings = await watchInjection(context);
    await unprotected(page, '<!doctype html><script>throw new Error("control")</script>');
    await page.goto(control);
    await expect.poll(() => findings).toContain('pageerror: control');
  });

  for (const kind of ['html', 'svg', 'fakeGif'] as const) {
    test(`${kind} servido sin cabeceras de protección deja sus marcas en la PWA`, async ({ page, context }) => {
      const findings = await watchInjection(context);
      await page.goto('/login');
      const type = kind === 'svg' ? 'image/svg+xml' : 'text/html; charset=utf-8';
      await unprotected(page, hostileFiles[kind].content, type);
      await page.evaluate((url) => void window.open(url, '_blank'), control);
      await expect.poll(() => findings).toContain('dialog: alert xss');
      await expect.poll(() => page.evaluate(() => (window as unknown as { __xss?: string }).__xss ?? null)).toBe('ran');
      expect(await page.evaluate(() => [document.cookie.includes('xss=ran'), localStorage.getItem('xss')])).toEqual([true, 'ran']);
    });
  }
});
