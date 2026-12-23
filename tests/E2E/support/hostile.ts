import { randomBytes } from 'node:crypto';
import { expect, type BrowserContext, type Locator, type Page } from '@playwright/test';

/**
 * Hostile names and contents, and the detectors that say whether any of it ran (issue 0175, pwa.md section 12).
 * specs/seguridad-detectores.spec.ts proves that each detector fires when the thing it watches does happen.
 */
export const payloads = [
  { key: 'img', value: '<img src=x onerror=alert(1)>' },
  { key: 'svg', value: '"><svg onload=alert(1)>' },
  { key: 'template', value: "{{constructor.constructor('alert(1)')()}}" },
] as const;

export const newTag = (): string => randomBytes(4).toString('hex');

/** Elements that only exist if a payload was parsed as markup. The PWA writes no `on…` attribute of its own. */
const injected = 'img[src="x"], svg[onload], [onerror], [onload]';

/**
 * Watches every page of the context for the signs of an injection: a JavaScript dialog, a `securitypolicyviolation`
 * event (CSP and Trusted Types), a console message about either and an uncaught error. Call it before the first
 * navigation; `findings` grows as they happen.
 */
export async function watchInjection(context: BrowserContext): Promise<string[]> {
  const findings: string[] = [];
  await context.exposeBinding('__dcViolation', (_source, text: string) => void findings.push(`violation: ${text}`));
  await context.addInitScript(() => {
    addEventListener('securitypolicyviolation', (event) => {
      const report = (window as unknown as { __dcViolation(text: string): void }).__dcViolation;
      report(`${event.effectiveDirective} ${event.blockedURI} ${event.sample}`);
    });
  });
  // Listen on the context, never on each page from `context.on('page')`: a popup can raise its dialog before the
  // subscription of its own page reaches the browser, which then dismisses it unseen.
  context.on('dialog', (dialog) => {
    findings.push(`dialog: ${dialog.type()} ${dialog.message()}`);
    void dialog.dismiss().catch(() => undefined);
  });
  context.on('console', (message) => {
    if (/Content Security Policy|Trusted ?Type|TrustedHTML|TrustedScript/i.test(message.text())) findings.push(`console: ${message.text()}`);
  });
  context.on('weberror', (webError) => findings.push(`pageerror: ${webError.error().message}`));
  return findings;
}

/** Nothing ran and no payload became an element of the page. */
export async function expectNoInjection(page: Page, findings: string[], screen: string): Promise<void> {
  await expect(page.locator(injected), `${screen}: elements made out of a name`).toHaveCount(0);
  expect(findings, `${screen}: dialogs, violations and errors`).toEqual([]);
}

/** The screen shows `text` literally (angle brackets, quotes and braces included) and nothing of it ran. */
export async function expectLiteral(page: Page, findings: string[], screen: string, target: Locator, text: string): Promise<void> {
  await expect(target.filter({ hasText: text }).first(), `${screen} shows the literal name`).toBeVisible();
  await expectNoInjection(page, findings, screen);
}

/** Presses «Cargar más» until `target` is on screen: the stack keeps the rows of the other tests. */
export async function reveal(page: Page, target: Locator): Promise<void> {
  const more = page.getByRole('button', { name: 'Cargar más', exact: true });
  await expect(async () => {
    if (!(await target.first().isVisible()) && (await more.isVisible())) await more.click();
    await expect(target.first()).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 60_000 });
}
