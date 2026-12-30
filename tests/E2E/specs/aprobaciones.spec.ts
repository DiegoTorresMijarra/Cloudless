import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { APPROVAL_ID, LONG_SUMMARY, stubApprovals } from '../support/approvals-stub';
import { expectNoA11yViolations } from '../support/axe';
import { createActiveUser, userPassword } from '../support/identity';
import { login } from '../support/pages';

// Approval inbox and detail (issues 0292-0294) with simulated answers: see support/approvals-stub.ts.
test.use({ serviceWorkers: 'block' });

async function signIn(page: Page, name: string): Promise<void> {
  const user = await createActiveUser('user', name);
  await login(page, user.userName, userPassword);
}

const approveButton = (page: Page) => page.getByRole('button', { name: 'Aprobar', exact: true });

/** Confirms in the dialog, ticking the «he comprobado» box if the operation asks for it. */
async function confirm(page: Page): Promise<void> {
  // isVisible() does not wait: before the dialog is painted it would say that there is no box to tick.
  await expect(page.getByTestId('confirm-approve')).toBeVisible();
  const understood = page.getByTestId('understood');
  if (await understood.isVisible()) await understood.check();
  await page.getByTestId('confirm-approve').click();
}

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`Aprobaciones, tema ${colorScheme}`, () => {
    test.use({ colorScheme });

    test('bandeja y detalle sin infracciones de accesibilidad', async ({ page }) => {
      await signIn(page, `e2e-bandeja-${colorScheme}`);
      await stubApprovals(page);
      await page.goto('/approvals');
      await expect(page.getByTestId('approval-row')).toHaveCount(1);
      await expectNoA11yViolations(page, 'lista de aprobaciones');
      await page.getByTestId('approval-row').getByRole('link').first().click();
      await expect(page).toHaveURL(new RegExp(`/approvals/${APPROVAL_ID}$`));
      await expect(approveButton(page)).toBeVisible();
      await expectNoA11yViolations(page, 'detalle de una aprobación');
      await approveButton(page).click();
      await expect(page.getByRole('alertdialog')).toBeVisible();
      await expectNoA11yViolations(page, 'diálogo de aprobación');
    });
  });
}

test('un texto largo se recorre con el teclado', async ({ page }) => {
  await signIn(page, 'e2e-texto-largo');
  await stubApprovals(page, { summary: LONG_SUMMARY });
  await page.goto(`/approvals/${APPROVAL_ID}`);
  const block = page.getByRole('group', { name: 'Resumen de la solicitud', exact: true });
  await expect(block).toContainText('fin-del-resumen');
  for (let i = 0; i < 40 && !(await block.evaluate((e) => e === document.activeElement)); i++) await page.keyboard.press('Tab');
  await expect(block).toBeFocused();
  await page.keyboard.press('End');
  await expect.poll(() => block.evaluate((e) => e.scrollHeight - e.clientHeight - e.scrollTop)).toBeLessThanOrEqual(1);
});

test('el foco vuelve a «Aprobar» al cancelar y va al resultado al aprobar', async ({ page }) => {
  await signIn(page, 'e2e-foco-aprobar');
  await stubApprovals(page);
  await page.goto(`/approvals/${APPROVAL_ID}`);
  await approveButton(page).click();
  await page.getByTestId('cancel-decision').click();
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(approveButton(page)).toBeFocused();
  await approveButton(page).click();
  await confirm(page);
  await expect(page.getByTestId('result')).toBeFocused();
});

test('en una pantalla baja el diálogo cabe y se puede confirmar', async ({ page }) => {
  await signIn(page, 'e2e-pantalla-baja');
  await stubApprovals(page, { summary: LONG_SUMMARY });
  await page.setViewportSize({ width: 360, height: 640 });
  await page.goto(`/approvals/${APPROVAL_ID}`);
  await approveButton(page).click();
  const dialog = page.getByRole('alertdialog');
  await expect(dialog).toBeVisible();
  const box = (await dialog.boundingBox())!;
  expect(box.y).toBeGreaterThanOrEqual(0);
  expect(box.y + box.height).toBeLessThanOrEqual(640);
  const button = page.getByTestId('confirm-approve');
  await button.scrollIntoViewIfNeeded();
  await expect(button).toBeInViewport({ ratio: 1 });
});

test('salir con la aprobación en vuelo avisa de que se perderá el secreto', async ({ page }) => {
  await signIn(page, 'e2e-en-vuelo');
  const approvals = await stubApprovals(page, { operation: 'identity.issue_token', shownOnce: { token: 'dc_ak_simulado' } });
  const release = approvals.holdApproval();
  await page.goto('/approvals');
  await page.getByTestId('approval-row').getByRole('link').first().click();
  await approveButton(page).click();
  await confirm(page);
  await page.goBack();
  const warning = page.getByRole('alertdialog');
  await expect(warning).toContainText('¿Salir antes de que termine?');
  await page.getByTestId('stay').click();
  await expect(page).toHaveURL(new RegExp(`/approvals/${APPROVAL_ID}$`));
  release();
  await expect(page.getByTestId('shown-once')).toBeFocused();
});
