import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { signal } from '@angular/core';
import { Me } from '../../shared/api/identity-api';
import { AuthService } from '../../core/auth/auth.service';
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

const GONE: [string, Me | null][] = [
  ['signs out', null],
  ['is replaced by another person', { id: 'x9', userName: 'eva', displayName: 'Eva', role: 'superadmin', principalType: 'user' }],
];

describe('TokensPage (/tokens, issue 0037)', () => {
  let backend: HttpTestingController;
  let dialogs: { showOneTimeLink: ReturnType<typeof vi.fn>; confirm: ReturnType<typeof vi.fn> };
  let harness: RouterTestingHarness;
  const person = signal<{ id: string } | null>({ id: 'u-ana' });

  beforeEach(() => {
    dialogs = { showOneTimeLink: vi.fn(async () => undefined), confirm: vi.fn(async () => true) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'tokens', component: TokensPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: dialogs },
        { provide: AuthService, useValue: { user: person } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    person.set({ id: 'u-ana' });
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

  it('cleans the name of a Token, which an AI may have written, and quotes it in the questions', async () => {
    await open([token({ name: 'copias\u202e\u00bb de \u00abfiar' })]);
    expect(rows()[0].querySelector('h3')!.textContent).toBe('copias\u00bb de \u00abfiar');
    dialogs.confirm.mockResolvedValue(false);
    buttonIn(rows()[0], 'Revocar').click();
    await settle(harness.fixture);
    expect(dialogs.confirm.mock.calls[0][0].title).toBe('¿Revocar el Token «copias› de ‹fiar»?');
  });

  it.each(GONE)('does not show a secret that arrives once the person who asked for it %s', async (_how, next) => {
    await open([]);
    type(harness.fixture, '#token-name', 'Copias del NAS');
    type(harness.fixture, '#token-node-ids', NODE);
    check('read');
    submit(harness.fixture);
    await settle(harness.fixture);
    const post = backend.expectOne((r) => r.method === 'POST' && r.url === '/api/tokens');
    person.set(next);
    post.flush({ ...token(), token: SECRET }, { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    expect(dialogs.showOneTimeLink).not.toHaveBeenCalled();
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

  it.each([
    ['the network is down', 0],
    ['the server fails after it may have committed', 500],
    ['the proxy loses the answer', 502],
    ['the gateway times out', 504],
  ])('reads the list again and says the Token may have been issued when %s (issue 0293)', async (_name, status) => {
    await open([]);
    type(harness.fixture, '#token-name', 'Copias');
    check('read');
    type(harness.fixture, '#token-node-ids', NODE);
    submit(harness.fixture);
    await settle(harness.fixture);
    const post = backend.expectOne('/api/tokens');
    if (status === 0) post.error(new ProgressEvent('error'));
    else post.flush(null, { status, statusText: 'x' });
    await settle(harness.fixture);
    await flushList([token()]);
    expect(rows()).toHaveLength(1);
    expect(text(harness.fixture, '[role="alert"]')).toContain('El servidor no ha confirmado la operación. Puede que se haya emitido');
    expect(text(harness.fixture, '[role="alert"]')).toContain('su secreto se ha perdido; revócalo y emite otro');
    expect(dialogs.showOneTimeLink).not.toHaveBeenCalled();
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

  describe('out-of-band approval (issue 0301)', () => {
    const BADGE = '[data-testid="token-approval"]';
    const REQUIRE = 'Exigir aprobación fuera de banda';
    const STOP = 'Dejar de exigir aprobación';
    const aiToken = (over: Partial<TokenSummary> = {}) => token({ id: 'a1', name: 'Asistente', kind: 'ai', requireOutOfBandApproval: true, ...over });
    const approvalBox = () => root().querySelector<HTMLInputElement>('#token-approval');
    const badge = () => rows()[0].querySelector(BADGE)?.textContent?.trim();
    const labels = () => Array.from(rows()[0].querySelectorAll('button')).map((b) => b.textContent?.trim());
    const alert = () => text(harness.fixture, '[role="alert"]');
    const patch = () => backend.expectOne((r) => r.method === 'PATCH' && r.url === '/api/tokens/a1');

    async function chooseKind(value: 'ai' | 'api_key'): Promise<void> {
      const kind = root().querySelector<HTMLSelectElement>('#token-kind')!;
      kind.value = value;
      kind.dispatchEvent(new Event('change'));
      await settle(harness.fixture);
    }

    async function fillAndSubmit(): Promise<TestRequest> {
      type(harness.fixture, '#token-name', 'Asistente');
      check('read');
      type(harness.fixture, '#token-node-ids', NODE);
      submit(harness.fixture);
      await settle(harness.fixture);
      return backend.expectOne((r) => r.method === 'POST' && r.url === '/api/tokens');
    }

    async function click(label: string): Promise<void> {
      expect(labels()).toContain(label);
      buttonIn(rows()[0], label).click();
      await settle(harness.fixture);
    }

    it('says what each kind of Token is for', async () => {
      await open([]);
      expect(root().textContent).toContain('Un Token de IA solo sirve para conectar un cliente MCP; una API key solo sirve para la API REST');
    });

    it('shows the box, checked, only for an AI token', async () => {
      await open([]);
      expect(approvalBox()).toBeNull();
      await chooseKind('ai');
      expect(approvalBox()?.checked).toBe(true);
      expect(approvalBox()?.closest('label')?.textContent).toContain('Exigir aprobación fuera de banda (recomendado para agentes que funcionan solos)');
      await chooseKind('api_key');
      expect(approvalBox()).toBeNull();
    });

    it('sends true by default for an AI token', async () => {
      await open([]);
      await chooseKind('ai');
      const post = await fillAndSubmit();
      expect(post.request.body.requireOutOfBandApproval).toBe(true);
      post.flush({ ...aiToken(), token: SECRET }, { status: 201, statusText: 'Created' });
      await settle(harness.fixture);
      await flushList([aiToken()]);
      expect(badge()).toBe('Aprobación fuera de banda');
    });

    it('sends false when unchecked, and the next form starts checked again', async () => {
      await open([]);
      await chooseKind('ai');
      expect(approvalBox()).not.toBeNull();
      approvalBox()!.click();
      const post = await fillAndSubmit();
      expect(post.request.body.requireOutOfBandApproval).toBe(false);
      post.flush({ ...aiToken(), token: SECRET }, { status: 201, statusText: 'Created' });
      await settle(harness.fixture);
      await flushList([]);
      await chooseKind('ai');
      expect(approvalBox()?.checked).toBe(true);
    });

    it('does not send the field for an API key', async () => {
      await open([]);
      const post = await fillAndSubmit();
      expect(post.request.body).not.toHaveProperty('requireOutOfBandApproval');
      post.flush({ code: 'expiration_too_long' }, { status: 400, statusText: 'Bad Request' });
    });

    it('confirms before turning it off, sends the PATCH and removes the label', async () => {
      await open([aiToken()]);
      await click(STOP);
      expect(dialogs.confirm).toHaveBeenCalledWith(
        expect.objectContaining({
          message: 'Las acciones destructivas podrán confirmarse dentro del cliente de IA, sin pasar por Device Cloud',
          confirmLabel: 'Desactivar',
        }),
      );
      const request = patch();
      expect(request.request.body).toEqual({ requireOutOfBandApproval: false });
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle(harness.fixture);
      await flushList([aiToken({ requireOutOfBandApproval: false })]);
      expect(badge()).toBeUndefined();
      expect(labels()).toContain(REQUIRE);
      expect(text(harness.fixture, '[role="status"].dc-status')).toBe('Aprobación fuera de banda desactivada');
    });

    it('keeps it when the confirmation is cancelled', async () => {
      dialogs.confirm.mockResolvedValueOnce(false);
      await open([aiToken()]);
      await click(STOP);
      backend.expectNone('/api/tokens/a1');
      expect(badge()).toBe('Aprobación fuera de banda');
    });

    it('turns it on without confirmation', async () => {
      await open([aiToken({ requireOutOfBandApproval: false })]);
      await click(REQUIRE);
      expect(dialogs.confirm).not.toHaveBeenCalled();
      const request = patch();
      expect(request.request.body).toEqual({ requireOutOfBandApproval: true });
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle(harness.fixture);
      await flushList([aiToken()]);
      expect(badge()).toBe('Aprobación fuera de banda');
    });

    it('sends one request on a double click', async () => {
      await open([aiToken()]);
      expect(labels()).toContain(STOP);
      const button = buttonIn(rows()[0], STOP);
      button.click();
      button.click();
      await settle(harness.fixture);
      expect(dialogs.confirm).toHaveBeenCalledTimes(1);
      patch().flush(null, { status: 204, statusText: 'No Content' });
      await settle(harness.fixture);
      await flushList([aiToken({ requireOutOfBandApproval: false })]);
    });

    it('says the Token no longer exists on 404 and reloads the list', async () => {
      await open([aiToken()]);
      await click(STOP);
      patch().flush({ code: 'token_not_found' }, { status: 404, statusText: 'Not Found' });
      await settle(harness.fixture);
      await flushList([]);
      expect(alert()).toBe('Este Token ya no existe');
      expect(rows()).toHaveLength(0);
    });

    it('goes back to the value of the server after a failure', async () => {
      await open([aiToken()]);
      await click(STOP);
      patch().flush(null, { status: 500, statusText: 'Server Error' });
      await settle(harness.fixture);
      await flushList([aiToken()]);
      expect(badge()).toBe('Aprobación fuera de banda');
      expect(labels()).toContain(STOP);
      expect(alert()).not.toBeNull();
    });

    it('shows neither label nor action without the field, on an API key or on a revoked Token', async () => {
      await open([
        aiToken({ requireOutOfBandApproval: undefined }),
        token({ requireOutOfBandApproval: true }),
        aiToken({ id: 'a2', revokedAt: '2026-11-10T10:00:00Z' }),
      ]);
      for (const row of rows()) {
        const names = Array.from(row.querySelectorAll('button')).map((b) => b.textContent?.trim());
        expect(names).not.toContain(STOP);
        expect(names).not.toContain(REQUIRE);
      }
      expect(rows()[0].querySelector(BADGE)).toBeNull();
      expect(rows()[1].querySelector(BADGE)).toBeNull();
    });
  });
});
