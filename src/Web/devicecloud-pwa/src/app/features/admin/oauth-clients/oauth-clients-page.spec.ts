import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../../app.routes';
import { AuthService } from '../../../core/auth/auth.service';
import { Me } from '../../../shared/api/identity-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { settle, submit, text, type } from '../../form-testing';
import { OAuthClientsPage } from './oauth-clients-page';

const URL_ = '/api/admin/oauth-clients';
const PWA = client({
  clientId: 'devicecloud-pwa',
  displayName: 'Device Cloud',
  kind: 'first_party_pwa',
  createdAt: null,
});
const CLAUDE = client({ clientId: 'c-1', displayName: 'Claude Desktop' });
const WEB = client({
  clientId: 'c-2',
  displayName: 'claude.ai',
  redirectUris: ['https://claude.ai/api/mcp/auth_callback'],
  clientType: 'confidential',
  secretRotatedAt: '2026-11-15T10:00:00Z',
});
const SECRET = 'dc_cs_0123456789';
const ME = { id: 'u-1' } as Me;
// The real route, so that its guard is part of what is tested; who may enter is guards.spec.ts.
const PAGE_ROUTE = routes
  .find((route) => route.path === '' && route.children)!
  .children!.flatMap((route) => (route.path === 'admin' ? (route.children ?? []) : [route]))
  .find((route) => route.path?.endsWith('oauth-clients'))!;

function client(values: Record<string, unknown>) {
  return {
    clientId: 'c',
    displayName: 'x',
    kind: 'third_party',
    redirectUris: ['http://127.0.0.1/callback'],
    allowedScopes: ['openid', 'dc.api'],
    createdAt: '2026-12-30T10:00:00Z',
    disabledAt: null,
    ...values,
  };
}

describe('OAuthClientsPage', () => {
  let backend: HttpTestingController;
  let confirm: ReturnType<typeof vi.fn>;
  let harness: RouterTestingHarness;
  let open_: ReturnType<typeof vi.fn>;
  const user = signal<Me | null>(ME);
  let gone: (() => void)[];

  beforeEach(() => {
    confirm = vi.fn().mockResolvedValue(true);
    open_ = vi.fn().mockResolvedValue(false);
    user.set(ME);
    gone = [];
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { ...PAGE_ROUTE, path: 'admin/oauth-clients', canActivate: [] },
          { path: 'elsewhere', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: { confirm, open: open_ } },
        {
          provide: AuthService,
          useValue: { user, onPersonGone: (l: () => void) => (gone.push(l), () => undefined) },
        },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const element = () => harness.fixture.nativeElement as HTMLElement;
  const all = (selector: string) => [...element().querySelectorAll<HTMLElement>(selector)];
  const rows = () => all('[data-testid="oauth-client-row"]');

  async function open(clients: unknown[] = [PWA, CLAUDE]) {
    harness = await RouterTestingHarness.create('/admin/oauth-clients');
    await list(clients);
  }

  async function list(clients: unknown[]) {
    const request = backend.expectOne(URL_);
    expect(request.request.method).toBe('GET');
    request.flush(clients as object);
    await settle(harness.fixture);
  }

  async function click(target: HTMLElement) {
    target.click();
    await settle(harness.fixture);
  }

  async function fill(name: string, uris: string) {
    type(harness.fixture, '#new-client-name', name);
    type(harness.fixture, '#new-client-uris', uris);
    submit(harness.fixture);
    await settle(harness.fixture);
  }

  it('lists the clients; those of Device Cloud cannot be edited nor disabled', async () => {
    await open();
    expect(rows()).toHaveLength(2);
    expect(rows()[0].textContent).toContain('De Device Cloud');
    expect(rows()[0].querySelector('button')).toBeNull();
    expect(rows()[1].textContent).toContain('Claude Desktop');
    expect(rows()[1].textContent).toContain('c-1');
    expect(rows()[1].textContent).toContain('http://127.0.0.1/callback');
    expect([...rows()[1].querySelectorAll('button')].map((b) => b.textContent?.trim())).toEqual([
      'Editar',
      'Desactivar',
    ]);
  });

  it('shows the name of a client as sanitized text', async () => {
    await open([client({ displayName: '<b>x</b>\u202E' + 'y'.repeat(300) })]);
    const name = rows()[0].querySelector('[data-testid="oauth-client-name"]')!;
    expect(name.textContent?.trim()).toBe('<b>x</b>' + 'y'.repeat(72) + '…');
    expect(name.children).toHaveLength(0);
  });

  it('creates a client and shows its client_id with instructions and a copy button', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    await open([PWA]);
    await fill(' Claude Desktop ', 'http://127.0.0.1/callback\n\n http://localhost/callback ');
    const post = backend.expectOne(URL_);
    expect(post.request.body).toEqual({
      displayName: 'Claude Desktop',
      redirectUris: ['http://127.0.0.1/callback', 'http://localhost/callback'],
      allowedScopes: ['openid', 'profile', 'offline_access', 'dc.api'],
    });
    post.flush({ clientId: 'c-1' }, { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    await list([PWA, CLAUDE]);
    expect(text(harness.fixture, '[data-testid="oauth-client-id"]')).toBe('c-1');
    const created = element().querySelector('[data-testid="oauth-client-created"]')!;
    expect(created.textContent).toContain('/.well-known/openid-configuration');
    expect(rows()).toHaveLength(2);
    await click(created.querySelector('button')!);
    expect(writeText).toHaveBeenCalledExactlyOnceWith('c-1');
  });

  it('sends one request while the creation is in flight', async () => {
    await open([]);
    await fill('a', 'http://127.0.0.1/callback');
    submit(harness.fixture);
    await settle(harness.fixture);
    backend
      .expectOne(URL_)
      .flush({ code: 'invalid_display_name' }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);
  });

  it.each([
    ['invalid_redirect_uri', '#new-client-uris', 'Alguna dirección de retorno no es válida'],
    ['invalid_display_name', '#new-client-name', 'El nombre visible no es válido'],
    ['invalid_scope', '#new-client-scope-openid', 'Elige al menos un alcance válido'],
  ])('marks the field of %s with the reason', async (code, selector, reason) => {
    await open([]);
    await fill('Claude', 'http://evil.example/callback');
    backend.expectOne(URL_).flush({ code }, { status: 400, statusText: 'Bad Request' });
    await settle(harness.fixture);
    const control = element().querySelector(selector)!;
    expect(control.getAttribute('aria-invalid')).toBe('true');
    const described = control.getAttribute('aria-describedby')!.split(' ');
    expect(
      described.map((id) => element().querySelector(`[id="${id}"]`)?.textContent).join(' '),
    ).toContain(reason);
  });

  it('edits the name, the redirect URIs and the scopes', async () => {
    await open();
    await click(rows()[1].querySelector('button')!);
    expect(element().querySelector<HTMLInputElement>('#edit-client-name')?.value).toBe(
      'Claude Desktop',
    );
    type(harness.fixture, '#edit-client-name', 'Claude');
    element()
      .querySelector('#edit-client-name')!
      .closest('form')!
      .dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
    const patch = backend.expectOne(`${URL_}/c-1`);
    expect(patch.request.method).toBe('PATCH');
    expect(patch.request.body).toEqual({
      displayName: 'Claude',
      redirectUris: CLAUDE.redirectUris,
      allowedScopes: CLAUDE.allowedScopes,
    });
    patch.flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    await list([{ ...CLAUDE, displayName: 'Claude' }]);
    expect(element().querySelector('#edit-client-name')).toBeNull();
  });

  it.each(['concurrent_update', 'client_not_found'])('reloads the list on %s', async (code) => {
    await open();
    await click(rows()[1].querySelector('button')!);
    element()
      .querySelector('#edit-client-name')!
      .closest('form')!
      .dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
    backend
      .expectOne(`${URL_}/c-1`)
      .flush({ code }, { status: code === 'client_not_found' ? 404 : 409, statusText: 'x' });
    await settle(harness.fixture);
    await list([PWA]);
    expect(rows()).toHaveLength(1);
    expect(element().querySelector('[role="alert"]')?.textContent).toContain(
      code === 'client_not_found'
        ? 'No existe o no tienes acceso'
        : 'Otra persona ha cambiado estos datos',
    );
  });

  it('disables a client only after confirmation', async () => {
    await open();
    confirm.mockResolvedValueOnce(false);
    await click(rows()[1].querySelectorAll('button')[1]);
    await click(rows()[1].querySelectorAll('button')[1]);
    expect(confirm).toHaveBeenCalledTimes(2);
    backend.expectOne(`${URL_}/c-1/disable`).flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    await list([{ ...CLAUDE, disabledAt: '2026-12-30T11:00:00Z' }]);
    expect(rows()[0].textContent).toContain('Desactivado');
    expect(rows()[0].querySelector('button')).toBeNull();
  });

  describe('confidential clients (issue 0309)', () => {
    const byId = <T extends HTMLElement = HTMLElement>(id: string) =>
      element().querySelector<T>(`[data-testid="${id}"]`);
    const secretInput = () => byId<HTMLInputElement>('shown-once-clientSecret');
    const secretOnScreen = () =>
      element().innerHTML.includes(SECRET) ||
      all('input, textarea').some((i) => (i as HTMLInputElement).value.includes(SECRET));
    const described = (selector: string) =>
      (element().querySelector(selector)?.getAttribute('aria-describedby') ?? '')
        .split(' ')
        .map((id) => element().querySelector(`[id="${id}"]`)?.textContent ?? '')
        .join(' ');

    async function choose(kind: 'public' | 'confidential') {
      const radio = element().querySelector<HTMLInputElement>(`#new-client-type-${kind}`);
      expect(radio, `radio ${kind}`).not.toBeNull();
      radio!.click();
      await settle(harness.fixture);
    }

    async function register(uris = 'https://claude.ai/api/mcp/auth_callback') {
      await choose('confidential');
      await fill('claude.ai', uris);
      return backend.expectOne(URL_);
    }

    async function answer(request: ReturnType<typeof backend.expectOne>) {
      request.flush(
        { clientId: 'c-2', clientSecret: SECRET },
        { status: 201, statusText: 'Created' },
      );
      await settle(harness.fixture);
    }

    async function registered() {
      await open([PWA]);
      await answer(await register());
      await list([PWA, WEB]);
    }

    const unloadWarns = () => {
      const unload = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(unload);
      return unload.defaultPrevented;
    };

    const signOut = async () => {
      user.set(null);
      gone.forEach((listener) => listener());
      await settle(harness.fixture);
    };

    it('offers the two types, public by default, each one explained', async () => {
      await open([]);
      expect(element().querySelector<HTMLInputElement>('#new-client-type-public')?.checked).toBe(
        true,
      );
      expect(element().textContent).toContain(
        'Público (aplicaciones de escritorio o de línea de órdenes, sin secreto)',
      );
      expect(element().textContent).toContain(
        'Confidencial (servicios web que guardan un secreto, como el conector de claude.ai)',
      );
    });

    it('registers a confidential client and shows client_id and secret once, with «Copiar»', async () => {
      const writeText = vi.fn().mockResolvedValue(undefined);
      Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
      await open([PWA]);
      const post = await register();
      expect(post.request.body.clientType).toBe('confidential');
      await answer(post);
      await list([PWA, WEB]);
      expect(byId<HTMLInputElement>('shown-once-clientId')?.value).toBe('c-2');
      expect(secretInput()?.value).toBe(SECRET);
      expect(byId('shown-once')!.textContent).toContain(
        'No se volverá a mostrar. Si lo pierdes, rota el secreto',
      );
      expect(element().textContent).not.toContain('No tiene secreto');
      expect(element().querySelector('[role="status"]')?.textContent ?? '').not.toContain(SECRET);
      await click(byId('copy-clientSecret')!);
      expect(writeText).toHaveBeenCalledExactlyOnceWith(SECRET);
      await click(byId('close-secret')!);
      expect(byId('shown-once')).toBeNull();
      expect(secretOnScreen()).toBe(false);
    });

    it.each([
      'http://127.0.0.1/callback',
      'https://localhost:8443/callback',
      'http://[::1]:5000/callback',
    ])('says on the field that %s needs https and does not send it', async (uri) => {
      await open([]);
      await choose('confidential');
      type(harness.fixture, '#new-client-name', 'x');
      type(harness.fixture, '#new-client-uris', `https://ok.example/cb\n${uri}`);
      await settle(harness.fixture);
      expect(element().querySelector('#new-client-uris')?.getAttribute('aria-invalid')).toBe(
        'true',
      );
      expect(described('#new-client-uris')).toContain('no admite 127.0.0.1, [::1] ni localhost');
      submit(harness.fixture);
      await settle(harness.fixture);
      backend.expectNone(URL_);
    });

    it('marks the field when the server rejects a loopback address', async () => {
      await open([]);
      const post = await register();
      post.flush(
        { code: 'invalid_redirect_uri', reason: 'loopback_not_allowed_for_confidential' },
        { status: 400, statusText: 'Bad Request' },
      );
      await settle(harness.fixture);
      expect(element().querySelector('#new-client-uris')?.getAttribute('aria-invalid')).toBe(
        'true',
      );
      expect(described('#new-client-uris')).toContain('no admite 127.0.0.1, [::1] ni localhost');
    });

    it('checks loopback when editing a confidential client, and never sends the type', async () => {
      await open([PWA, WEB]);
      await click(rows()[1].querySelector('button')!);
      const form = () => element().querySelector('#edit-client-uris')!.closest('form')!;
      const save = async (uris: string) => {
        type(harness.fixture, '#edit-client-uris', uris);
        form().dispatchEvent(new Event('submit'));
        await settle(harness.fixture);
      };
      await save('http://localhost:8080/cb');
      expect(described('#edit-client-uris')).toContain('no admite 127.0.0.1, [::1] ni localhost');
      backend.expectNone(`${URL_}/c-2`);
      await save('https://other.example/cb');
      const patch = backend.expectOne(`${URL_}/c-2`);
      expect(Object.keys(patch.request.body).sort()).toEqual([
        'allowedScopes',
        'displayName',
        'redirectUris',
      ]);
      patch.flush(
        { code: 'invalid_redirect_uri', reason: 'loopback_not_allowed_for_confidential' },
        { status: 400, statusText: 'Bad Request' },
      );
      await settle(harness.fixture);
      expect(described('#edit-client-uris')).toContain('no admite 127.0.0.1, [::1] ni localhost');
    });

    it('marks the type on client_type_immutable', async () => {
      await open([PWA, WEB]);
      await click(rows()[1].querySelector('button')!);
      element()
        .querySelector('#edit-client-uris')!
        .closest('form')!
        .dispatchEvent(new Event('submit'));
      await settle(harness.fixture);
      backend
        .expectOne(`${URL_}/c-2`)
        .flush({ code: 'client_type_immutable' }, { status: 400, statusText: 'Bad Request' });
      await settle(harness.fixture);
      expect(described('#edit-client-type')).toContain(
        'El tipo de cliente no se puede cambiar; registra otro',
      );
    });

    it('lists the type of each client and the date of the secret of a confidential one', async () => {
      await open([CLAUDE, WEB]);
      expect(rows()[0].textContent).toContain('Público');
      expect(rows()[0].querySelector('[data-testid="oauth-client-secret-date"]')).toBeNull();
      expect(rows()[1].textContent).toContain('Confidencial');
      expect(
        rows()[1].querySelector('[data-testid="oauth-client-secret-date"]')?.textContent,
      ).toContain('2026');
    });

    it('warns before leaving while the secret is in flight or not copied, and stays if asked to', async () => {
      await open([PWA]);
      const post = await register();
      expect(unloadWarns()).toBe(true);
      const router = TestBed.inject(Router);
      expect(await router.navigateByUrl('/elsewhere')).toBe(false);
      expect(open_.mock.lastCall![1].data.cancelId).toBe('stay');
      await answer(post);
      await list([PWA, WEB]);
      expect(unloadWarns()).toBe(true);
      expect(await router.navigateByUrl('/elsewhere')).toBe(false);
      expect(secretInput()?.value).toBe(SECRET);
    });

    it('erases the secret when the person leaves the page', async () => {
      await registered();
      open_.mockResolvedValue(true);
      expect(await TestBed.inject(Router).navigateByUrl('/elsewhere')).toBe(true);
      await settle(harness.fixture);
      expect(document.body.innerHTML).not.toContain(SECRET);
    });

    it('asks before another registration replaces a secret not yet copied', async () => {
      await registered();
      await choose('confidential');
      await fill('other', 'https://other.example/cb');
      expect(open_).toHaveBeenCalledOnce();
      backend.expectNone(URL_);
      expect(secretInput()?.value).toBe(SECRET);
    });

    it('erases the secret when the Session ends', async () => {
      await registered();
      expect(secretInput()?.value).toBe(SECRET);
      await signOut();
      expect(secretOnScreen()).toBe(false);
      expect(byId('shown-once')).toBeNull();
    });

    it('does not paint a late answer for whoever came after', async () => {
      await open([PWA]);
      const post = await register();
      await signOut();
      user.set({ id: 'u-2' } as Me);
      await answer(post);
      expect(secretOnScreen()).toBe(false);
      expect(byId('shown-once')).toBeNull();
      expect(byId('oauth-client-created')).toBeNull();
    });
  });

  describe('MCP scope (issue 0309)', () => {
    const box = (prefix: string, scope: string) =>
      element().querySelector<HTMLInputElement>(`[id="${prefix}-client-scope-${scope}"]`);
    const scopesError = (prefix: string) =>
      element().querySelector(`[id="${prefix}-client-scopes-error"]`)?.textContent ?? '';
    const TOGETHER = 'dc.api y dc.mcp no pueden ir juntos';

    it('offers dc.mcp, explained and not selected by default', async () => {
      await open([]);
      expect(box('new', 'dc.mcp')?.checked).toBe(false);
      expect(box('new', 'dc.api')?.checked).toBe(true);
      expect(box('new', 'dc.mcp')!.closest('label')!.textContent).toContain(
        'Usar Device Cloud como herramienta de una IA',
      );
    });

    it('warns about dc.mcp with dc.api before sending, unchecking nothing', async () => {
      await open([]);
      await click(box('new', 'dc.mcp')!);
      expect(scopesError('new')).toContain(TOGETHER);
      await fill('claude.ai', 'https://claude.ai/cb');
      backend.expectNone(URL_);
      expect(box('new', 'dc.mcp')!.checked).toBe(true);
      expect(box('new', 'dc.api')!.checked).toBe(true);

      await click(box('new', 'dc.api')!);
      expect(scopesError('new')).toBe('');
      submit(harness.fixture);
      await settle(harness.fixture);
      const post = backend.expectOne(URL_);
      expect(post.request.body.allowedScopes).toEqual([
        'openid',
        'profile',
        'offline_access',
        'dc.mcp',
      ]);
      post.flush({ clientId: 'c-3' }, { status: 201, statusText: 'Created' });
      await settle(harness.fixture);
      await list([]);
    });

    it('keeps dc.mcp of an edited client when something else is saved', async () => {
      await open([client({ clientId: 'c-4', allowedScopes: ['openid', 'dc.mcp'] })]);
      await click(rows()[0].querySelector('button')!);
      expect(box('edit', 'dc.mcp')?.checked).toBe(true);
      expect(box('edit', 'dc.api')?.checked).toBe(false);
      expect(box('edit', 'dc.mcp')!.closest('label')!.textContent).toContain(
        'herramienta de una IA',
      );
      type(harness.fixture, '#edit-client-name', 'Renamed');
      element()
        .querySelector('#edit-client-name')!
        .closest('form')!
        .dispatchEvent(new Event('submit'));
      await settle(harness.fixture);
      const patch = backend.expectOne(`${URL_}/c-4`);
      expect(patch.request.body.allowedScopes).toEqual(['openid', 'dc.mcp']);
      patch.flush({});
      await settle(harness.fixture);
      await list([]);
    });
  });

  describe('confidential registration without an answer (issue 0309)', () => {
    const MAYBE = 'Puede que se haya registrado';

    async function send(kind: 'public' | 'confidential') {
      await open([PWA]);
      await click(element().querySelector<HTMLElement>(`#new-client-type-${kind}`)!);
      await fill('claude.ai', 'https://claude.ai/cb');
      return backend.expectOne(URL_);
    }

    it.each([
      ['the network is down', 0],
      ['the gateway times out', 504],
      ['the server fails after it may have committed', 500],
      ['the proxy loses the answer', 502],
    ])('reads the list again and says so when %s', async (_name, status) => {
      const post = await send('confidential');
      if (status === 0) post.error(new ProgressEvent('error'));
      else post.flush(null, { status, statusText: 'Gateway Timeout' });
      await settle(harness.fixture);
      await list([PWA, WEB]);
      expect(rows()).toHaveLength(2);
      expect(element().textContent).toContain(MAYBE);
      expect(element().textContent).toContain('El servidor no ha confirmado la operación.');
      expect(element().textContent).toContain('su secreto se ha perdido; rota su secreto');
    });

    it('does not say it for a public client', async () => {
      const post = await send('public');
      post.error(new ProgressEvent('error'));
      await settle(harness.fixture);
      expect(element().textContent).toContain('No se puede conectar con el servidor');
      expect(element().textContent).not.toContain(MAYBE);
    });
  });

  describe('secret rotation (issue 0310)', () => {
    const NEW = 'dc_cs_rotated_987';
    const ROTATE = `${URL_}/c-2/secret`;
    const PUBLIC_WEB = client({ clientId: 'c-3', displayName: 'Other' });
    const OFF = { ...WEB, clientId: 'c-4', disabledAt: '2026-12-01T00:00:00Z' };
    const rotated = { ...WEB, secretRotatedAt: '2027-03-09T10:00:00Z' };
    const byId = <T extends HTMLElement = HTMLElement>(id: string) =>
      element().querySelector<T>(`[data-testid="${id}"]`);
    const secretValue = () => byId<HTMLInputElement>('shown-once-clientSecret')?.value;
    const onScreen = (secret = NEW) =>
      element().innerHTML.includes(secret) ||
      all('input, textarea').some((i) => (i as HTMLInputElement).value.includes(secret));
    const rotateButtons = () =>
      all('button').filter((b) => b.textContent?.trim() === 'Rotar secreto');

    async function rotate() {
      expect(rotateButtons()).toHaveLength(1);
      await click(rotateButtons()[0]);
    }

    async function request() {
      await open([PWA, WEB]);
      await rotate();
      return backend.expectOne(ROTATE);
    }

    async function answer(post: ReturnType<typeof backend.expectOne>, secret = NEW) {
      post.flush({ clientSecret: secret, rotatedAt: rotated.secretRotatedAt });
      await settle(harness.fixture);
    }

    async function done() {
      await answer(await request());
      await list([PWA, rotated]);
    }

    it('is offered only on the confidential clients that are active', async () => {
      await open([PWA, PUBLIC_WEB, WEB, OFF]);
      expect(rotateButtons()).toHaveLength(1);
      expect(rows()[2].contains(rotateButtons()[0])).toBe(true);
    });

    it('asks first, saying what stops working, and sends nothing if refused', async () => {
      await open([PWA, WEB]);
      confirm.mockResolvedValueOnce(false);
      await rotate();
      const { message } = confirm.mock.lastCall![0];
      expect(message).toContain('El secreto anterior deja de valer al momento');
      expect(message).toContain('se cierran todas las conexiones del cliente');
      backend.expectNone(ROTATE);
    });

    it('shows the new secret once, updates the date and forgets it on close', async () => {
      await open([PWA, WEB]);
      const before = byId('oauth-client-secret-date')!.textContent;
      await rotate();
      const post = backend.expectOne(ROTATE);
      expect(post.request.method).toBe('POST');
      await answer(post);
      await list([PWA, rotated]);
      expect(byId<HTMLInputElement>('shown-once-clientId')?.value).toBe('c-2');
      expect(secretValue()).toBe(NEW);
      expect(byId('oauth-client-secret-date')!.textContent).not.toBe(before);
      expect(JSON.stringify({ ...localStorage, ...sessionStorage })).not.toContain(NEW);
      await click(byId('close-secret')!);
      expect(onScreen()).toBe(false);
    });

    it('warns before leaving while the secret is in flight or not copied', async () => {
      const post = await request();
      const router = TestBed.inject(Router);
      expect(await router.navigateByUrl('/elsewhere')).toBe(false);
      expect(open_.mock.lastCall![1].data.cancelId).toBe('stay');
      await answer(post);
      await list([PWA, rotated]);
      expect(await router.navigateByUrl('/elsewhere')).toBe(false);
      expect(secretValue()).toBe(NEW);
    });

    it('asks before replacing a secret not yet copied', async () => {
      await done();
      await rotate();
      expect(open_).toHaveBeenCalledOnce();
      backend.expectNone(ROTATE);
      expect(secretValue()).toBe(NEW);
      open_.mockResolvedValueOnce(true);
      await rotate();
      await answer(backend.expectOne(ROTATE), 'dc_cs_third');
      await list([PWA, rotated]);
      expect(secretValue()).toBe('dc_cs_third');
    });

    it('does not paint a late answer for whoever came after', async () => {
      const post = await request();
      user.set(null);
      gone.forEach((listener) => listener());
      user.set({ id: 'u-2' } as Me);
      await answer(post);
      expect(onScreen()).toBe(false);
      expect(byId('shown-once')).toBeNull();
    });

    it('does not rotate for whoever came while the question was open', async () => {
      await open([PWA, WEB]);
      let yes!: (value: boolean) => void;
      confirm.mockReturnValueOnce(new Promise<boolean>((resolve) => (yes = resolve)));
      await rotate();
      user.set({ id: 'u-2' } as Me);
      yes(true);
      await settle(harness.fixture);
      backend.expectNone(ROTATE);
    });

    it.each([
      ['the network is down', 0],
      ['the gateway times out', 504],
      ['the server fails after it may have committed', 500],
      ['the proxy loses the answer', 502],
    ])('reads the list again and says what may have happened when %s', async (_name, status) => {
      const post = await request();
      if (status === 0) post.error(new ProgressEvent('error'));
      else post.flush(null, { status, statusText: 'Gateway Timeout' });
      await settle(harness.fixture);
      await list([PWA, rotated]);
      expect(element().querySelector('[role="alert"]')?.textContent).toContain(
        'El servidor no ha confirmado la operación. Puede que el secreto anterior ya no valga: vuelve a rotarlo',
      );
      expect(byId('shown-once')).toBeNull();
      expect(rotateButtons()[0].hasAttribute('disabled')).toBe(false);
    });

    it.each([
      ['concurrent_update', 409, 'Otra persona ha cambiado estos datos'],
      ['client_disabled', 409, 'El cliente está desactivado'],
      ['client_not_confidential', 409, 'El cliente es público: no tiene secreto'],
      ['client_is_first_party', 409, 'Los clientes de Device Cloud no se pueden cambiar'],
      ['client_not_found', 404, 'No existe o no tienes acceso'],
    ])('says why on %s and reads the list again', async (code, status, reason) => {
      const post = await request();
      post.flush({ code }, { status, statusText: 'x' });
      await settle(harness.fixture);
      await list([PWA]);
      expect(element().querySelector('[role="alert"]')?.textContent).toContain(reason);
    });
  });
});
