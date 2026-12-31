import type { Page } from '@playwright/test';
import { linkDevice } from '../support/devices';
import { test, expect } from '../support/fixtures';
import { expectNoA11yViolations } from '../support/axe';
import { userPassword } from '../support/identity';
import { connectAi, type Connection } from '../support/mcp-client';

// Approval inbox and detail (issues 0292-0294) with real requests left by a test client of an AI (issue 0297).
// The service worker is blocked so that page.route sees the calls of the application.
test.use({ serviceWorkers: 'block' });

const approveButton = (page: Page) => page.getByRole('button', { name: 'Aprobar', exact: true });

/** A request to send the folder to the trash: a short summary and no password. */
async function askToTrash(page: Page, prefix: string): Promise<{ connection: Connection; approvalId: string }> {
  const connection = await connectAi(page, prefix, ['Ver y descargar', 'Enviar a la papelera y borrar definitivamente']);
  const approvalId = await connection.client.ask('delete_node', { nodeId: connection.folderId });
  return { connection, approvalId };
}

/** A request for a Job with twenty long paths, quoted whole in the summary: a long text. It asks for the password. */
async function askForLongJob(page: Page, prefix: string): Promise<string> {
  const { client, bearer, folderId } = await connectAi(page, prefix, ['Ver y descargar', 'Gestionar copias de seguridad']);
  const device = await linkDevice(bearer, 'Portátil', 'linux');
  return client.ask('create_backup_job', {
    deviceId: device.device_id,
    name: 'Documentos',
    targetFolderId: folderId,
    sources: Array.from({ length: 20 }, (_, i) => ({
      name: `Origen ${i + 1}`,
      clientPath: `/home/usuario/una/ruta/bastante/larga/con/muchas/carpetas/${i + 1}${i === 19 ? '/fin-del-resumen' : ''}`,
    })),
    schedule: { kind: 'interval', intervalMinutes: 60, timeZone: 'Europe/Madrid', wifiOnly: false, chargingOnly: false },
  });
}

/** Ticks the «he comprobado» box of the dialog and confirms. */
async function confirm(page: Page): Promise<void> {
  await page.getByTestId('understood').check();
  await page.getByTestId('confirm-approve').click();
}

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`Aprobaciones, tema ${colorScheme}`, () => {
    test.use({ colorScheme });

    test('bandeja y detalle sin infracciones de accesibilidad', async ({ page }) => {
      test.slow();
      const { approvalId } = await askToTrash(page, `e2e-bandeja-${colorScheme}`);
      await page.goto('/approvals');
      await expect(page.getByTestId('approval-row')).toHaveCount(1);
      await expectNoA11yViolations(page, 'lista de aprobaciones');
      await page.getByTestId('approval-row').getByRole('link').first().click();
      await expect(page).toHaveURL(new RegExp(`/approvals/${approvalId}$`));
      await expect(approveButton(page)).toBeVisible();
      await expectNoA11yViolations(page, 'detalle de una aprobación');
      await approveButton(page).click();
      await expect(page.getByRole('alertdialog')).toBeVisible();
      await expectNoA11yViolations(page, 'diálogo de aprobación');
    });
  });
}

test('un texto largo se recorre con el teclado', async ({ page }) => {
  test.slow();
  const approvalId = await askForLongJob(page, 'e2e-texto-largo');
  await page.goto(`/approvals/${approvalId}`);
  const block = page.getByRole('group', { name: 'Resumen de la solicitud', exact: true });
  await expect(block).toContainText('fin-del-resumen');
  for (let i = 0; i < 40 && !(await block.evaluate((e) => e === document.activeElement)); i++) await page.keyboard.press('Tab');
  await expect(block).toBeFocused();
  await page.keyboard.press('End');
  await expect.poll(() => block.evaluate((e) => e.scrollHeight - e.clientHeight - e.scrollTop)).toBeLessThanOrEqual(1);
});

test('el foco vuelve a «Aprobar» al cancelar y va al resultado al aprobar', async ({ page }) => {
  test.slow();
  const { approvalId } = await askToTrash(page, 'e2e-foco-aprobar');
  await page.goto(`/approvals/${approvalId}`);
  await approveButton(page).click();
  await page.getByTestId('cancel-decision').click();
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(approveButton(page)).toBeFocused();
  await approveButton(page).click();
  await confirm(page);
  await expect(page.getByTestId('result')).toBeFocused();
});

test('en una pantalla baja el diálogo cabe y se puede confirmar', async ({ page }) => {
  test.slow();
  const approvalId = await askForLongJob(page, 'e2e-pantalla-baja');
  await page.setViewportSize({ width: 360, height: 640 });
  await page.goto(`/approvals/${approvalId}`);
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
  test.slow();
  const { client, folderId } = await connectAi(page, 'e2e-en-vuelo', ['Ver y descargar']);
  const approvalId = await client.ask('issue_token', {
    name: 'Token de la prueba',
    expiresAt: new Date(Date.now() + 24 * 60 * 60 * 1000).toISOString(),
    scopeNodeIds: [folderId],
    scopeActions: ['read'],
  });

  // The server answers at once; its real answer is held until the person has tried to leave.
  let release!: () => void;
  const released = new Promise<void>((resolve) => (release = resolve));
  let answered = 0;
  await page.route(`**/api/approvals/${approvalId}/approve`, async (route) => {
    const response = await route.fetch();
    answered = response.status();
    await released;
    await route.fulfill({ response });
  });

  await page.goto('/approvals');
  await page.getByTestId('approval-row').getByRole('link').first().click();
  await approveButton(page).click();
  await page.getByLabel('Contraseña', { exact: true }).fill(userPassword);
  await confirm(page);
  await expect.poll(() => answered).toBe(200);
  await page.goBack();
  const warning = page.getByRole('alertdialog');
  await expect(warning).toContainText('¿Salir antes de que termine?');
  await page.getByTestId('stay').click();
  await expect(page).toHaveURL(new RegExp(`/approvals/${approvalId}$`));
  release();
  await expect(page.getByTestId('shown-once')).toBeFocused();
});
