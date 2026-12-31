import type { Page } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { pwaUrl } from '../support/config';
import { test, expect } from '../support/fixtures';
import { createActiveUser, superadmin, uniqueUserName, userPassword } from '../support/identity';
import { connectAi, McpClient, type Connection } from '../support/mcp-client';
import { api } from '../support/nodes';
import { login } from '../support/pages';

// Issue 0297: from the consent to the decision, against the real server, with a test client of an AI.

const GRANT = ['Ver y descargar', 'Enviar a la papelera y borrar definitivamente'];

/** Opens the request from the inbox, as the person does. */
async function openFromInbox(page: Page, approvalId: string): Promise<void> {
  await page.goto('/approvals');
  await page.locator(`a[href$="/approvals/${approvalId}"]`).click();
  await expect(page).toHaveURL(`${pwaUrl}/approvals/${approvalId}`);
}

async function approve(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Aprobar', exact: true }).click();
  await page.getByTestId('understood').check();
  await page.getByTestId('confirm-approve').click();
}

async function trashNames(connection: Connection): Promise<string[]> {
  const response = await api(connection.bearer, 'GET', `/api/spaces/${connection.space.id}/trash`);
  expect(response.status).toBe(200);
  return ((await response.json()) as { items: { name: string }[] }).items.map((item) => item.name);
}

test('de la autorización a la aprobación: la carpeta acaba en la papelera y la IA lo ve', async ({ page }) => {
  test.slow();
  const connection = await connectAi(page, 'e2e-ana', GRANT);
  const approvalId = await connection.client.ask('delete_node', { nodeId: connection.folderId });
  expect((await connection.client.approval(approvalId)).status).toBe('pending');
  expect(await trashNames(connection)).toEqual([]);

  await openFromInbox(page, approvalId);
  await approve(page);
  await expect(page.getByTestId('result')).toBeFocused();

  await expect.poll(async () => (await connection.client.approval(approvalId)).status).toBe('succeeded');
  expect(await trashNames(connection)).toEqual(['Fotos']);
});

test('consentimiento engañoso: junto al nombre se ven el destino real y el client_id', async ({ page }) => {
  const client = await McpClient.register('Device Cloud (oficial)', 'https://phishing.example/callback');
  const user = await createActiveUser('user', 'e2e-engano');
  await login(page, user.userName, userPassword);
  await page.goto(client.authorizeUrl());

  await expect(page.getByTestId('consent-client-name')).toHaveText('Device Cloud (oficial)');
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    // What the person reads without scrolling, not what the document holds.
    for (const shown of [page.getByText('phishing.example', { exact: true }), page.getByText(client.clientId, { exact: true })]) {
      await expect(shown).toBeVisible();
      await expect(shown).toBeInViewport({ ratio: 1 });
    }
    await expectNoA11yViolations(page, `consentimiento engañoso (${colorScheme})`);
  }
});

test('rechazar: la IA ve rejected y no se toca nada', async ({ page }) => {
  test.slow();
  const connection = await connectAi(page, 'e2e-rechazo', GRANT);
  const approvalId = await connection.client.ask('delete_node', { nodeId: connection.folderId });
  await openFromInbox(page, approvalId);
  await page.getByRole('button', { name: 'Rechazar', exact: true }).click();
  await page.getByTestId('confirm-reject').click();
  await expect(page.getByTestId('result')).toBeFocused();

  await expect.poll(async () => (await connection.client.approval(approvalId)).status).toBe('rejected');
  expect(await trashNames(connection)).toEqual([]);
});

test('revocar la conexión: la siguiente llamada a /mcp recibe 401', async ({ page }) => {
  test.slow();
  const connection = await connectAi(page, 'e2e-revocar', GRANT);
  const before = await connection.client.request('get_approval', { approvalId: crypto.randomUUID() });
  expect(before.status).toBe(200);

  await page.goto('/account/connections');
  await expect(page.getByTestId('connection')).toHaveCount(1);
  await page.getByTestId('connection-revoke').click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Revocar', exact: true }).click();
  await expect(page.getByText('Conexión revocada', { exact: true })).toBeVisible();

  const after = await connection.client.request('get_approval', { approvalId: crypto.randomUUID() });
  expect(after.status).toBe(401);
});

test('superadmin solo mira: ni la lista ni el detalle ajeno permiten aprobar', async ({ page, browser }) => {
  test.slow();
  const connection = await connectAi(page, 'e2e-mirada', GRANT);
  const approvalId = await connection.client.ask('delete_node', { nodeId: connection.folderId });

  const context = await browser.newContext();
  try {
    const boss = await context.newPage();
    await login(boss, superadmin.userName, superadmin.password);
    await boss.goto('/approvals');
    await boss.getByTestId('scope-all').click();
    await expect(boss.getByTestId('scope-all')).toHaveAttribute('aria-pressed', 'true');
    const row = boss.getByTestId('approval-row').filter({ has: boss.locator(`a[href$="/approvals/${approvalId}"]`) });
    await expect(row).toContainText(connection.user.userName);
    await expect(row.getByRole('button')).toHaveCount(0);

    await row.getByRole('link').first().click();
    await expect(boss).toHaveURL(`${pwaUrl}/approvals/${approvalId}`);
    // Q113: the superadmin may stop somebody else's request, never approve it.
    await expect(boss.getByRole('button', { name: 'Rechazar', exact: true })).toBeVisible();
    await expect(boss.getByRole('button', { name: 'Aprobar', exact: true })).toHaveCount(0);
  } finally {
    await context.close();
  }
  expect((await connection.client.approval(approvalId)).status).toBe('pending');
});

test('si el Nodo cambia antes de aprobar, la persona lee por qué no se ha hecho nada y la IA ve el fallo', async ({ page }) => {
  test.slow();
  const connection = await connectAi(page, 'e2e-cambiado', GRANT);
  const approvalId = await connection.client.ask('delete_node', { nodeId: connection.folderId });
  await openFromInbox(page, approvalId);
  await expect(page.getByRole('button', { name: 'Aprobar', exact: true })).toBeVisible();

  const renamed = await api(connection.bearer, 'PATCH', `/api/nodes/${connection.folderId}`, { name: uniqueUserName('Otra') });
  expect(renamed.status).toBe(204);
  // First the page notices that what it shows is old; approving what is there now finds that it is not what was asked.
  await approve(page);
  await expect(page.getByTestId('notice')).toHaveText('Ha cambiado desde que la abriste; revísala otra vez');
  expect((await connection.client.approval(approvalId)).status).toBe('pending');
  await approve(page);

  await expect(page.getByText('Lo que se iba a cambiar ha cambiado desde la petición; no se ha hecho nada')).toBeVisible();
  await expect.poll(async () => (await connection.client.approval(approvalId)).status).toBe('failed');
  expect((await connection.client.approval(approvalId)).failureCode).toBe('approval_target_changed');
  expect(await trashNames(connection)).toEqual([]);
});
