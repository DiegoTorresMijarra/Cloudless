import type { Page } from '@playwright/test';

/**
 * No tool of the server creates an approval request yet, so the answers of /api/approvals are supplied here. This does
 * NOT test the screens against the server. The only place that pretends: issue 0297 replaces it with real requests.
 */
export const APPROVAL_ID = '00000000-0000-4000-8000-000000000003';

/** An approval request as approvals.md section 10 answers it. */
const stub = {
  id: APPROVAL_ID,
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

/** A summary far longer than a phone screen. */
export const LONG_SUMMARY = `${'Enviar a la papelera muchas carpetas. '.repeat(120)}fin-del-resumen`;

export async function stubApprovals(page: Page, over: Partial<typeof stub> & { shownOnce?: Record<string, string> } = {}) {
  const { shownOnce, ...fields } = over;
  let detail = { ...stub, ...fields };
  let release = () => {};
  let gate: Promise<void> = Promise.resolve();

  await page.route(/\/api\/approvals(\?[^/]*)?$/, (route) => route.fulfill({ json: { items: [detail], nextCursor: null } }));
  await page.route(`**/api/approvals/${APPROVAL_ID}`, (route) => route.fulfill({ json: detail }));
  await page.route(`**/api/approvals/${APPROVAL_ID}/approve`, async (route) => {
    await gate;
    detail = { ...detail, status: 'executed', canDecide: false, canReject: false, version: 2 };
    await route.fulfill({ json: { ...(shownOnce ? { shownOnce } : {}) } });
  });

  return {
    /** The approval stays in flight until the returned function is called. */
    holdApproval(): () => void {
      gate = new Promise((resolve) => (release = resolve));
      return () => release();
    },
  };
}
