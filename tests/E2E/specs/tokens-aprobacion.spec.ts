import { test, expect } from '../support/fixtures';
import { createActiveUser, userPassword } from '../support/identity';
import { login } from '../support/pages';
import { expectNoA11yViolations } from '../support/axe';
import { personalRootNodeId } from '../support/storage';

// Issue 0301: out-of-band approval of AI Tokens, at issue time and afterwards. Needs the server of issue 0259.
const BOX = 'Exigir aprobación fuera de banda (recomendado para agentes que funcionan solos)';
const WARNING = 'Las acciones destructivas podrán confirmarse dentro del cliente de IA, sin pasar por Device Cloud';

/** An approval request as approvals.md section 10 answers it. */
const approvalStub = {
  id: '00000000-0000-4000-8000-000000000003',
  operation: 'storage.trash_node',
  status: 'pending',
  summary: 'Enviar a la papelera la carpeta «Fotos»',
  requester: { kind: 'token', label: 'agente' },
  createdAt: '2026-01-01T10:00:00Z',
  expiresAt: '2099-01-01T10:00:00Z',
  view: { targets: [{ role: 'target', kind: 'folder', name: 'Fotos', path: 'Casa/Fotos', fileCount: 12 }] },
  viewHash: 'view-1',
  paramsHash: 'params-1',
  version: 1,
  canDecide: true,
  canReject: true,
  requiresReauthentication: false,
};

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`Aprobación fuera de banda, tema ${colorScheme}`, () => {
    test.use({ colorScheme });

    test('emitir un Token de IA la exige y se puede desactivar y volver a exigir', async ({ page }) => {
      const user = await createActiveUser('user', `e2e-aprobacion-${colorScheme}`);
      const node = await personalRootNodeId(user.userName);
      await login(page, user.userName, userPassword);
      await page.goto('/tokens');

      // An API key has no box.
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Tokens');
      await expect(page.getByText('una API key solo sirve para la API REST')).toBeVisible();
      await expect(page.getByLabel(BOX)).toHaveCount(0);

      await page.getByLabel('Tipo', { exact: true }).selectOption('ai');
      await expect(page.getByLabel(BOX)).toBeChecked();
      await page.getByLabel('Nombre', { exact: true }).fill('Asistente');
      await page.getByLabel('Leer (read)').check();
      await page.getByLabel('Identificadores de Nodo').fill(node);
      await expectNoA11yViolations(page, 'emisión de un Token de IA');
      await page.getByRole('button', { name: 'Emitir el Token' }).click();
      await page.getByRole('dialog').getByRole('button', { name: 'Cerrar' }).click();

      const row = page.getByTestId('token-row').filter({ hasText: 'Asistente' });
      const badge = row.getByTestId('token-approval');
      await expect(badge).toHaveText('Aprobación fuera de banda');
      await expectNoA11yViolations(page, 'lista con un Token de IA');

      await row.getByRole('button', { name: 'Dejar de exigir aprobación', exact: true }).click();
      const dialog = page.getByRole('alertdialog');
      await expect(dialog).toContainText(WARNING);
      await expectNoA11yViolations(page, 'confirmación al desactivar');
      await dialog.getByRole('button', { name: 'Desactivar', exact: true }).click();
      await expect(page.getByRole('status').filter({ hasText: 'Aprobación fuera de banda desactivada' })).toBeVisible();
      await expect(row.getByTestId('token-status')).toHaveText('Vigente');
      await expect(badge).toHaveCount(0);

      // Read again from the server, and turned on without confirmation.
      await page.reload();
      await row.getByRole('button', { name: 'Exigir aprobación fuera de banda', exact: true }).click();
      await expect(badge).toHaveText('Aprobación fuera de banda');
      await expect(dialog).toHaveCount(0);
    });

    // No tool of the server creates an approval request yet (the MCP tools answer "not implemented"), so the answers of
    // /api/approvals are supplied here to let axe see the list and the detail. This does NOT test them against the server.
    test.describe('pantallas de aprobaciones con respuestas simuladas', () => {
      test.use({ serviceWorkers: 'block' });

      test('lista y detalle sin infracciones de accesibilidad', async ({ page }) => {
        test.info().annotations.push({ type: 'stub', description: 'GET /api/approvals and /api/approvals/{id}' });
        const user = await createActiveUser('user', `e2e-bandeja-${colorScheme}`);
        await login(page, user.userName, userPassword);
        await page.route(/\/api\/approvals(\?[^/]*)?$/, (route) => route.fulfill({ json: { items: [approvalStub], nextCursor: null } }));
        await page.route(`**/api/approvals/${approvalStub.id}`, (route) => route.fulfill({ json: approvalStub }));

        await page.goto('/approvals');
        await expect(page.getByTestId('approval-row')).toHaveCount(1);
        await expectNoA11yViolations(page, 'lista de aprobaciones');

        await page.getByTestId('approval-row').getByRole('link').first().click();
        await expect(page).toHaveURL(new RegExp(`/approvals/${approvalStub.id}$`));
        await expect(page.getByRole('button', { name: 'Aprobar', exact: true })).toBeVisible();
        await expectNoA11yViolations(page, 'detalle de una aprobación');
      });
    });
  });
}
