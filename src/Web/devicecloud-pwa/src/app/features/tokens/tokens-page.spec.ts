import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { TokenSummary } from '../../shared/api/token-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle, submit, text, type } from '../form-testing';
import { dateAfter } from '../../shared/tokens/token-form-rules';
import { TokensPage } from './tokens-page';

const NODE = '0f8fad5b-d9cb-469f-a165-70867728950e';
const SECRET = 'dc_ak_Ab12Cd34Ef56_c2VjcmV0LXNlY3JldC1zZWNyZXQtc2VjcmV0LXNlY3JldA';

const token = (over: Partial<TokenSummary> = {}): TokenSummary => ({
  id: 't1',
  name: 'Copias del NAS',
  kind: 'api_key',
  prefix: 'Ab12Cd34Ef56',
  scopeNodeIds: [NODE],
  scopeActions: ['read'],
  createdAt: '2026-11-01T10:00:00Z',
  expiresAt: '2099-01-01T10:00:00Z',
  lastUsedAt: null,
  revokedAt: null,
  ...over,
});

describe('TokensPage (/tokens, issue 0037)', () => {
  let backend: HttpTestingController;
  let dialogs: { showOneTimeLink: ReturnType<typeof vi.fn>; confirm: ReturnType<typeof vi.fn> };
  let harness: RouterTestingHarness;

  beforeEach(() => {
    dialogs = { showOneTimeLink: vi.fn(async () => undefined), confirm: vi.fn(async () => true) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'tokens', component: TokensPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: dialogs },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  async function flushList(tokens: TokenSummary[]): Promise<TestRequest> {
    const request = backend.expectOne((r) => r.method === 'GET' && r.url === '/api/tokens');
    request.flush(tokens);
    await settle(harness.fixture);
    return request;
  }

  async function open(tokens: TokenSummary[]): Promise<TestRequest> {
    harness = await RouterTestingHarness.create('/tokens');
    return flushList(tokens);
  }

  const root = () => harness.routeNativeElement as HTMLElement;
  const rows = () => Array.from(root().querySelectorAll<HTMLElement>('[data-testid="token-row"]'));
  const buttonIn = (element: HTMLElement, label: string) =>
    Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;
  const checkbox = (action: string) => root().querySelector<HTMLInputElement>(`input[type="checkbox"][data-action="${action}"]`)!;
  const fieldError = (field: string) => text(harness.fixture, `#token-${field}-error`);

  function check(action: string): void {
    const box = checkbox(action);
    box.checked = true;
    box.dispatchEvent(new Event('change'));
  }

  it('lists own Tokens, revoked ones included, showing only the prefix', async () => {
    const request = await open([token(), token({ id: 't2', name: 'Viejo', kind: 'ai', revokedAt: '2026-11-10T10:00:00Z' })]);
    expect(request.request.params.get('includeRevoked')).toBe('true');
    expect(request.request.params.has('ownerId')).toBe(false);
    expect(text(harness.fixture, 'h1')).toBe('Tokens');
    expect(rows()).toHaveLength(2);
    expect(text(harness.fixture, '[data-testid="token-prefix"]')).toBe('dc_ak_Ab12Cd34Ef56_…');
    expect(rows()[0].querySelector('[data-testid="token-status"]')?.textContent?.trim()).toBe('Vigente');
    expect(rows()[1].querySelector('[data-testid="token-status"]')?.textContent?.trim()).toBe('Revocado');
    expect(rows()[1].querySelector('[data-testid="token-prefix"]')?.textContent?.trim()).toBe('dc_ai_Ab12Cd34Ef56_…');
  });

  it('marks an expired Token', async () => {
    await open([token({ expiresAt: '2020-01-01T00:00:00Z' })]);
    expect(rows()[0].querySelector('[data-testid="token-status"]')?.textContent?.trim()).toBe('Caducado');
  });

  it('offers the actions of the catalog without share, admin and token.issue', async () => {
    await open([]);
    const offered = Array.from(root().querySelectorAll<HTMLInputElement>('input[type="checkbox"][data-action]')).map((c) => c.dataset['action']);
    expect(offered).toEqual(['read', 'write', 'delete', 'restore', 'move', 'history', 'backup.manage']);
    const form = text(harness.fixture, 'form') ?? '';
    for (const forbidden of ['share', 'admin', 'token.issue']) expect(form).not.toContain(forbidden);
  });

  it('proposes an expiry in 30 days and does not send an incomplete form', async () => {
    await open([]);
    expect(root().querySelector<HTMLInputElement>('#token-expires-on')!.value).toBe(dateAfter(new Date(), 30));
    type(harness.fixture, '#token-expires-on', '');
    submit(harness.fixture);
    await settle(harness.fixture);
    backend.expectNone('/api/tokens');
    expect(fieldError('name')).toBe('Escribe un nombre para el Token');
    expect(fieldError('actions')).toBe('Elige al menos una acción');
    expect(fieldError('node-ids')).toBe('Escribe al menos un identificador de Nodo');
    expect(fieldError('expires-on')).toBe('Elige la fecha de caducidad');
    expect(root().querySelector('#token-name')!.getAttribute('aria-invalid')).toBe('true');
  });

  it('issues a Token, shows its secret once and then lists only its prefix', async () => {
    await open([]);
    type(harness.fixture, '#token-name', 'Copias del NAS');
    check('read');
    type(harness.fixture, '#token-node-ids', NODE);
    submit(harness.fixture);
    await settle(harness.fixture);

    const post = backend.expectOne((r) => r.method === 'POST' && r.url === '/api/tokens');
    expect(post.request.body).toMatchObject({ name: 'Copias del NAS', kind: 'api_key', scopeNodeIds: [NODE], scopeActions: ['read'] });
    const days = (Date.parse(post.request.body.expiresAt) - Date.now()) / 86_400_000;
    expect(days).toBeGreaterThan(29.9);
    expect(days).toBeLessThanOrEqual(30);
    post.flush(
      { ...token(), token: SECRET, expiresAt: post.request.body.expiresAt },
      { status: 201, statusText: 'Created' },
    );
    await settle(harness.fixture);

    expect(dialogs.showOneTimeLink).toHaveBeenCalledTimes(1);
    expect(dialogs.showOneTimeLink.mock.calls[0][0]).toMatchObject({ url: SECRET, copyLabel: 'Copiar el token' });
    expect(dialogs.showOneTimeLink.mock.calls[0][0].notice).toContain('No se volverá a mostrar');
    await flushList([token()]);
    expect(text(harness.fixture, '[role="status"].dc-status')).toBe('Token emitido');
    expect(root().textContent).not.toContain(SECRET);
    expect(text(harness.fixture, '[data-testid="token-prefix"]')).toBe('dc_ak_Ab12Cd34Ef56_…');
    expect(root().querySelector<HTMLInputElement>('#token-name')!.value).toBe('');
  });

  it('issues an AI token when chosen', async () => {
    await open([]);
    type(harness.fixture, '#token-name', 'Asistente');
    const kind = root().querySelector<HTMLSelectElement>('#token-kind')!;
    kind.value = 'ai';
    kind.dispatchEvent(new Event('change'));
    check('read');
    check('backup.manage');
    type(harness.fixture, '#token-node-ids', NODE);
    submit(harness.fixture);
    await settle(harness.fixture);
    const post = backend.expectOne('/api/tokens');
    expect(post.request.body).toMatchObject({ kind: 'ai', scopeActions: ['read', 'backup.manage'] });
    post.flush({ code: 'expiration_too_long' }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('La caducidad supera el máximo que permite el servidor');
  });

  it('shows forbidden_scope_action if the server refuses an action', async () => {
    await open([]);
    type(harness.fixture, '#token-name', 'Copias');
    check('write');
    type(harness.fixture, '#token-node-ids', NODE);
    submit(harness.fixture);
    await settle(harness.fixture);
    backend.expectOne('/api/tokens').flush({ code: 'forbidden_scope_action' }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('Un Token no puede tener las acciones share, admin ni token.issue');
    expect(dialogs.showOneTimeLink).not.toHaveBeenCalled();
  });

  it('revokes a Token after confirming', async () => {
    await open([token()]);
    buttonIn(rows()[0], 'Revocar').click();
    await settle(harness.fixture);
    expect(dialogs.confirm).toHaveBeenCalledWith(expect.objectContaining({ confirmLabel: 'Revocar' }));
    backend.expectOne((r) => r.method === 'POST' && r.url === '/api/tokens/t1/revoke').flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    await flushList([token({ revokedAt: '2026-12-01T10:00:00Z' })]);
    expect(text(harness.fixture, '[role="status"].dc-status')).toBe('Token revocado');
    expect(rows()[0].querySelector('[data-testid="token-status"]')?.textContent?.trim()).toBe('Revocado');
    expect(Array.from(rows()[0].querySelectorAll('button')).map((b) => b.textContent?.trim())).not.toContain('Revocar');
  });

  it('does not revoke when the confirmation is cancelled', async () => {
    dialogs.confirm.mockResolvedValueOnce(false);
    await open([token()]);
    buttonIn(rows()[0], 'Revocar').click();
    await settle(harness.fixture);
    backend.expectNone('/api/tokens/t1/revoke');
  });
});
