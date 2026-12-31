import { ApiError } from '../../core/http/api-error';
import { scopeRejection } from '../../shared/grants/grant-scope';
import { Dialog } from '@angular/cdk/dialog';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { AuthService } from '../../core/auth/auth.service';
import { BROWSER_LOCATION } from '../../core/browser';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle, text } from '../form-testing';
import { ConsentPage } from './consent-page';

const REDIRECT = '/connect/authorize?client_id=c-1&dc_consent=ticket';
const ANA = { id: 'u-ana', userName: 'ana' };
const PHOTOS = { nodeId: 'n-photos', name: 'Fotos', spaceId: 's-1', path: 'Casa/Fotos' };

function request(displayName = 'Claude Desktop', scopes = ['openid', 'offline_access', 'dc.api'], extra: object = {}) {
  return {
    user: ANA,
    client: {
      clientId: 'c-1',
      displayName,
      redirectHost: '127.0.0.1',
      registeredBy: { userName: 'root', displayName: 'root' },
      registeredAt: '2026-11-01T10:00:00Z',
    },
    scopes,
    ...extra,
  };
}

function grant(extra: object = {}) {
  return {
    existingGrant: {
      version: 3,
      scopeNodeIds: ['n-docs'],
      scopeActions: ['read'],
      requireOutOfBandApproval: true,
      nodes: [{ id: 'n-docs', name: 'Docs', path: 'Casa/Docs' }],
      ...extra,
    },
  };
}

@Component({ selector: 'app-picker-stub', template: '<p>Casa/Fotos</p>' })
class PickerStub {}

describe('ConsentPage', () => {
  let backend: HttpTestingController;
  let auth: Record<
    'onPersonGone' | 'getValidAccessToken' | 'ensureSession' | 'refresh' | 'handleUnauthenticated' | 'beginAuthorize' | 'rememberReturnUrl',
    ReturnType<typeof vi.fn>
  > & { user: ReturnType<typeof signal<{ id: string; userName: string } | null>> };
  let dialogs: { open: ReturnType<typeof vi.fn> };
  let location: { assign: ReturnType<typeof vi.fn> };
  let harness: RouterTestingHarness;

  beforeEach(() => {
    auth = {
      user: signal<{ id: string; userName: string } | null>(ANA),
      getValidAccessToken: vi.fn().mockResolvedValue('token-of-the-pwa'),
      onPersonGone: vi.fn().mockReturnValue(() => undefined),
      rememberReturnUrl: vi.fn(),
      ensureSession: vi.fn().mockResolvedValue(true),
      refresh: vi.fn().mockResolvedValue(true),
      handleUnauthenticated: vi.fn(),
      beginAuthorize: vi.fn(),
    };
    location = { assign: vi.fn() };
    dialogs = { open: vi.fn().mockResolvedValue(PHOTOS) };
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'consent', component: ConsentPage }]),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: auth },
        { provide: BROWSER_LOCATION, useValue: location },
        { provide: AppDialogs, useValue: dialogs },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const element = () => harness.fixture.nativeElement as HTMLElement;
  const one = (id: string) => element().querySelector<HTMLElement>(`[data-testid="${id}"]`);
  const scopes = () =>
    [...element().querySelectorAll('[data-testid="consent-scope"]')].map((e) =>
      e.textContent?.trim(),
    );

  async function open(url = '/consent?requestId=ticket%2Fa') {
    harness = await RouterTestingHarness.create(url);
  }

  async function answer(body: unknown, status = 200) {
    backend
      .expectOne('/api/auth/consent/ticket%2Fa')
      .flush(body as object, { status, statusText: String(status) });
    await settle(harness.fixture);
  }

  async function click(id: string) {
    one(id)!.click();
    await settle(harness.fixture);
  }

  const box = (action: string) => element().querySelector<HTMLInputElement>(`input[data-action="${action}"]`);
  const approvalBox = () => one('scope-require-approval') as HTMLInputElement | null;
  const approve = () => one('consent-approve') as HTMLButtonElement;
  const folders = () =>
    [...element().querySelectorAll('[data-testid="scope-folder"]')].map((li) =>
      li.textContent!.replace(/\s+/g, ' ').trim(),
    );

  async function tick(input: HTMLInputElement | null) {
    expect(input).not.toBeNull();
    input!.click();
    await settle(harness.fixture);
  }

  async function addFolder() {
    expect(one('scope-add-folder')).not.toBeNull();
    await click('scope-add-folder');
  }

  async function fill() {
    await addFolder();
    await tick(box('read'));
  }

  async function permissions(nodeId: string, actions: string[] | 404) {
    const call = backend.expectOne(`/api/nodes/${nodeId}/permissions/mine`);
    if (actions === 404) call.flush({ code: 'node_not_found' }, { status: 404, statusText: 'Not Found' });
    else call.flush({ actions });
    await settle(harness.fixture);
  }

  async function post() {
    await click('consent-approve');
    return backend.expectOne('/api/auth/consent');
  }

  it('is a route outside the shell, with no guard: it does not open a Session of the PWA', () => {
    const route = routes.find((r) => r.path === 'consent');
    expect(route).toBeDefined();
    expect(route?.canActivate).toBeUndefined();
  });

  it('reads the request with the login cookie, never with the access token of the PWA', async () => {
    await open();
    const get = backend.expectOne('/api/auth/consent/ticket%2Fa');
    expect(get.request.headers.has('Authorization')).toBe(false);
    get.flush(request());
    await settle(harness.fixture);
    expect(auth.beginAuthorize).not.toHaveBeenCalled();
  });

  it('shows the name, the client_id, the host, the scopes in plain language and what the client cannot do', async () => {
    await open();
    await answer(request());
    expect(text(harness.fixture, 'h1')).toBe('Autorizar una aplicación');
    expect(one('consent-client-name')?.textContent?.trim()).toBe('Claude Desktop');
    expect(one('consent-client-id')?.textContent?.trim()).toBe('c-1');
    expect(one('consent-redirect-host')?.textContent?.trim()).toBe('127.0.0.1');
    expect(scopes()).toEqual([
      'Identificarte en Device Cloud',
      'Seguir conectada cuando no la estés usando',
      'Usar Device Cloud en tu nombre, con tus permisos sobre Espacios y carpetas',
    ]);
    expect(one('consent-notice')?.textContent?.trim()).toBe(
      'Este cliente no podrá compartir, administrar, emitir Tokens, gestionar usuarios ni Jobs sin que lo apruebes aparte en la PWA',
    );
  });

  it('never hides an unknown scope: it shows it as it is, without control characters', async () => {
    await open();
    await answer(request('x', ['openid', 'dc.new\u202Escope', 'constructor']));
    expect(scopes()).toEqual(['Identificarte en Device Cloud', 'dc.newscope', 'constructor']);
  });

  it('shows a name with HTML as text', async () => {
    await open();
    await answer(request('<img src=x onerror=alert(1)><b>Device Cloud</b>'));
    const name = one('consent-client-name')!;
    expect(name.textContent?.trim()).toBe('<img src=x onerror=alert(1)><b>Device Cloud</b>');
    expect(name.children).toHaveLength(0);
    expect(element().querySelector('img')).toBeNull();
  });

  it('removes bidirectional characters from the name and truncates a very long one', async () => {
    await open();
    await answer(request('\u202Eevil\u2066 ' + 'n'.repeat(500)));
    expect(one('consent-client-name')?.textContent?.trim()).toBe('evil ' + 'n'.repeat(59) + '…');
  });

  it('does not give the initial focus to «Aprobar»', async () => {
    await open();
    await answer(request());
    const buttons = [...element().querySelectorAll('button')].map((b) => b.textContent?.trim());
    expect(buttons.slice(-2)).toEqual(['Denegar', 'Aprobar']);
    expect(element().querySelector('[autofocus]')).toBeNull();
    expect(document.activeElement).not.toBe(one('consent-approve'));
  });

  it.each([
    ['consent-approve', true],
    ['consent-deny', false],
  ])(
    '%s sends the decision with X-DC-Antiforgery and navigates to redirectUri',
    async (button, approve) => {
      await open();
      await answer(request());
      if (approve) await fill();
      await click(button);
      const post = backend.expectOne('/api/auth/consent');
      expect(post.request.method).toBe('POST');
      expect(post.request.body).toEqual(
        approve
          ? {
              requestId: 'ticket/a',
              approve,
              scopeNodeIds: ['n-photos'],
              scopeActions: ['read'],
              requireOutOfBandApproval: false,
            }
          : { requestId: 'ticket/a', approve, scopeNodeIds: [], scopeActions: [] },
      );
      expect(post.request.headers.has('X-DC-Antiforgery')).toBe(true);
      expect(post.request.headers.has('Authorization')).toBe(false);
      post.flush({ redirectUri: REDIRECT });
      await settle(harness.fixture);
      expect(location.assign).toHaveBeenCalledExactlyOnceWith(REDIRECT);
    },
  );

  it('sends one request on a double click', async () => {
    await open();
    await answer(request());
    await fill();
    one('consent-approve')!.click();
    one('consent-approve')!.click();
    one('consent-deny')!.click();
    await settle(harness.fixture);
    backend.expectOne('/api/auth/consent').flush({ redirectUri: REDIRECT });
    await settle(harness.fixture);
    one('consent-approve')?.click();
    await settle(harness.fixture);
    expect(location.assign).toHaveBeenCalledOnce();
  });

  it.each(['https://evil.example/cb', '//evil.example', '/\\evil.example'])(
    'does not navigate to %s',
    async (redirectUri) => {
      await open();
      await answer(request());
      await fill();
      await click('consent-approve');
      backend.expectOne('/api/auth/consent').flush({ redirectUri });
      await settle(harness.fixture);
      expect(location.assign).not.toHaveBeenCalled();
      expect(one('consent-error')?.textContent).toContain(
        'El servidor ha respondido con una dirección no válida',
      );
      expect(one('consent-approve')).toBeNull();
    },
  );

  it('explains a 401 of the read: start again from the application, without buttons nor a new Session', async () => {
    await open();
    await answer(null, 401);
    expect(one('consent-error')?.textContent).toContain(
      'vuelve a la aplicación que pedía acceso y empieza de nuevo',
    );
    expect(one('consent-approve')).toBeNull();
    expect(one('consent-deny')).toBeNull();
    expect(auth.refresh).not.toHaveBeenCalled();
    expect(auth.handleUnauthenticated).not.toHaveBeenCalled();
    expect(auth.beginAuthorize).not.toHaveBeenCalled();
    expect(location.assign).not.toHaveBeenCalled();
  });

  it('explains a 401 of the decision the same way', async () => {
    await open();
    await answer(request());
    await fill();
    await click('consent-approve');
    backend.expectOne('/api/auth/consent').flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle(harness.fixture);
    expect(one('consent-error')?.textContent).toContain('empieza de nuevo');
    expect(one('consent-approve')).toBeNull();
    expect(auth.handleUnauthenticated).not.toHaveBeenCalled();
  });

  it.each([404, 400])(
    'shows a clear message without buttons on consent_request_invalid (%i)',
    async (status) => {
      await open();
      if (status === 404) {
        await answer({ code: 'consent_request_invalid' }, 404);
      } else {
        await answer(request());
        await fill();
        await click('consent-approve');
        backend
          .expectOne('/api/auth/consent')
          .flush({ code: 'consent_request_invalid' }, { status, statusText: 'Bad Request' });
        await settle(harness.fixture);
      }
      expect(one('consent-error')?.textContent).toContain(
        'Esta solicitud de acceso no es válida, ha caducado o ya se ha respondido',
      );
      expect(one('consent-approve')).toBeNull();
      expect(one('consent-deny')).toBeNull();
    },
  );

  it('shows the same message without a requestId, and asks for nothing', async () => {
    await open('/consent');
    await settle(harness.fixture);
    expect(one('consent-error')?.textContent).toContain(
      'Esta solicitud de acceso no es válida, ha caducado o ya se ha respondido',
    );
  });

  it('keeps the buttons to retry after a failure that is not of the request', async () => {
    await open();
    await answer(request());
    await fill();
    await click('consent-approve');
    backend.expectOne('/api/auth/consent').flush({}, { status: 500, statusText: 'Error' });
    await settle(harness.fixture);
    expect(element().querySelector('[role="alert"]')?.textContent).toContain('Algo ha fallado');
    await click('consent-approve');
    backend.expectOne('/api/auth/consent').flush({ redirectUri: REDIRECT });
    await settle(harness.fixture);
    expect(location.assign).toHaveBeenCalledExactlyOnceWith(REDIRECT);
  });

  describe('scope (issue 0293)', () => {
    it('says who registered the client and when, and whose account gets the access', async () => {
      await open();
      await answer(request('Asistente oficial de Device Cloud'));
      expect(one('consent-registered-by')?.textContent?.replace(/\s+/g, ' ').trim()).toBe(
        'Registrado por root el 1 de noviembre de 2026',
      );
      expect(one('consent-subject')?.textContent).toContain('Vas a dar acceso a la cuenta de ana');
    });

    it('can be answered when the server does not say who registered the client', async () => {
      await open();
      const body = request();
      delete (body.client as { registeredBy?: object }).registeredBy;
      await answer(body);
      expect(one('consent-registered-by')?.textContent?.replace(/\s+/g, ' ').trim()).toBe(
        'Registrado el 1 de noviembre de 2026',
      );
      await fill();
      (await post()).flush({ redirectUri: REDIRECT });
    });

    it('treats the name of who registered and of the folders as untrusted text', async () => {
      await open();
      const body = request();
      body.client.registeredBy.displayName = '\u202E<b>x</b>';
      dialogs.open.mockResolvedValue({ ...PHOTOS, path: 'Casa/\u202Esotof' });
      await answer(body);
      expect(one('consent-registered-by')?.textContent).toContain('<b>x</b>');
      expect(element().innerHTML).not.toContain('\u202E');
      await addFolder();
      expect(folders()[0]).toContain('Casa/sotof');
      expect(element().textContent).not.toContain('\u202E');
    });

    it('chooses a folder with the picker of token.issue and sends the chosen scope', async () => {
      await open();
      await answer(request());
      expect(approve().disabled).toBe(true);
      await tick(box('read'));
      expect(approve().disabled).toBe(true);
      await addFolder();
      expect(dialogs.open.mock.calls[0][1].data).toEqual(expect.objectContaining({ action: 'token.issue', withPath: true }));
      expect(folders()[0]).toContain('Casa/Fotos');
      expect(approve().disabled).toBe(false);
      expect(approvalBox()?.checked).toBe(false);
      await tick(approvalBox());
      const call = await post();
      expect(call.request.body).toEqual({
        requestId: 'ticket/a',
        approve: true,
        scopeNodeIds: ['n-photos'],
        scopeActions: ['read'],
        requireOutOfBandApproval: true,
      });
      call.flush({ redirectUri: REDIRECT });
    });

    it('keeps «Aprobar» disabled without an action', async () => {
      await open();
      await answer(request());
      await addFolder();
      expect(approve().disabled).toBe(true);
    });

    it('starts from the grant in force, sends its version and shows what is widened', async () => {
      await open();
      await answer(request('x', ['openid'], grant()));
      await permissions('n-docs', ['read', 'token.issue']);
      expect(folders()).toHaveLength(1);
      expect(folders()[0]).toContain('Casa/Docs');
      expect(box('read')?.checked).toBe(true);
      expect(approvalBox()?.checked).toBe(true);
      expect(one('scope-widened')).toBeNull();
      await addFolder();
      await tick(box('delete'));
      await tick(approvalBox());
      expect(folders()[1]).toContain('Nueva');
      expect(one('scope-widened')?.textContent).toContain('Amplías el acceso');
      const call = await post();
      expect(call.request.body).toEqual({
        requestId: 'ticket/a',
        approve: true,
        scopeNodeIds: ['n-docs', 'n-photos'],
        scopeActions: ['read', 'delete'],
        requireOutOfBandApproval: false,
        ifMatch: 3,
      });
      call.flush({ redirectUri: REDIRECT });
    });

    it('marks and does not send the folders of the grant that are gone or cannot be granted', async () => {
      await open();
      await answer(
        request('x', ['openid'], grant({
          scopeNodeIds: ['n-gone', 'n-denied', 'n-hidden', 'n-docs'],
          nodes: [
            { id: 'n-denied', name: 'Luis', path: 'Luis' },
            { id: 'n-hidden', name: 'Oculta', path: 'Oculta' },
            { id: 'n-docs', name: 'Docs', path: 'Casa/Docs' },
          ],
        })),
      );
      await permissions('n-denied', ['read']);
      await permissions('n-hidden', 404);
      await permissions('n-docs', ['token.issue']);
      expect(folders()[0]).toContain('Ya no existe');
      expect(folders()[1]).toContain('no tienes permiso para concederla');
      expect(folders()[2]).toContain('Ya no existe');
      const call = await post();
      expect(call.request.body.scopeNodeIds).toEqual(['n-docs']);
      call.flush({ redirectUri: REDIRECT });
    });

    it('reloads on 412, keeps what was chosen and warns', async () => {
      await open();
      await answer(request());
      await fill();
      (await post()).flush({ code: 'grant_version_mismatch' }, { status: 412, statusText: 'Precondition Failed' });
      await settle(harness.fixture);
      await answer(request('x', ['openid'], grant({ version: 4 })));
      expect(element().querySelector('[role="alert"]')?.textContent).toContain(
        'Otra persona cambió esta conexión; revisa los datos',
      );
      expect(folders().join()).toContain('Casa/Fotos');
      const call = await post();
      expect(call.request.body).toEqual(expect.objectContaining({ scopeNodeIds: ['n-photos'], ifMatch: 4 }));
      call.flush({ redirectUri: REDIRECT });
    });

    it('does not show the old grant as current when the reload after a 412 fails', async () => {
      await open();
      await answer(request('x', ['openid'], grant()));
      await permissions('n-docs', ['token.issue']);
      (await post()).flush({ code: 'grant_version_mismatch' }, { status: 412, statusText: 'Precondition Failed' });
      await settle(harness.fixture);
      await answer({ code: 'internal_error' }, 500);
      expect(one('consent-current-grant')).toBeNull();
      expect(element().querySelector('[role="alert"]')?.textContent).toContain('no se ha podido volver a leer');
    });

    it('says that too many folders were chosen', () => {
      const folders = Array.from({ length: 51 }, (_, i) => ({ id: `n-${i}`, path: `Casa/${i}` }));
      const rejected = scopeRejection({ status: 400, code: 'invalid_scope' } as ApiError, { folders, actions: ['read'], requireApproval: false });
      expect(rejected?.foldersError).toContain('demasiadas carpetas');
    });

    it('shows the grant created meanwhile after a 412 of a screen opened without one', async () => {
      await open();
      await answer(request());
      await fill();
      (await post()).flush({ code: 'grant_version_mismatch' }, { status: 412, statusText: 'Precondition Failed' });
      await settle(harness.fixture);
      await answer(request('x', ['openid'], grant({ version: 1, requireOutOfBandApproval: false })));
      expect(one('consent-current-grant')?.textContent).toContain('Casa/Docs');
      expect(one('consent-current-grant')?.textContent).toContain('Ver y descargar');
      expect(one('consent-current-grant')?.textContent).toContain('Se quitará');
      expect(folders()).toHaveLength(1);
      expect(folders()[0]).toContain('Casa/Fotos');
      expect(folders()[0]).toContain('Nueva');
      expect(one('scope-widened')).not.toBeNull();
      expect(location.assign).not.toHaveBeenCalled();
      const call = await post();
      expect(call.request.body).toEqual(expect.objectContaining({ scopeNodeIds: ['n-photos'], ifMatch: 1 }));
      call.flush({ redirectUri: REDIRECT });
    });

    it('marks the folder in the trash of a 400 invalid_scope with nodeId', async () => {
      await open();
      await answer(request());
      await fill();
      (await post()).flush({ code: 'invalid_scope', nodeId: 'n-photos' }, { status: 400, statusText: 'x' });
      await settle(harness.fixture);
      expect(folders()[0]).toContain('Está en la papelera');
      expect(approve().disabled).toBe(true);
    });

    it.each([
      [400, 'grant_scope_required', 'scope-folders-error', 'Elige al menos una carpeta y una acción'],
      [400, 'forbidden_scope_action', 'scope-actions-error', 'no puede'],
      [400, 'invalid_scope', 'scope-folders-error', 'El alcance no es válido'],
    ])('marks the field of %i %s', async (status, code, field, message) => {
      await open();
      await answer(request());
      await fill();
      (await post()).flush({ code }, { status, statusText: 'x' });
      await settle(harness.fixture);
      expect(one(field)?.textContent).toContain(message);
      expect(approve()).not.toBeNull();
    });

    it.each([
      [403, 'node_action_denied', 'no tienes permiso para concederla'],
      [404, 'node_not_found', 'Ya no existe'],
    ])('marks the folder of %i %s', async (status, code, reason) => {
      await open();
      await answer(request());
      await fill();
      (await post()).flush({ code, nodeId: 'n-photos' }, { status, statusText: 'x' });
      await settle(harness.fixture);
      expect(folders()[0]).toContain(reason);
      expect(approve().disabled).toBe(true);
    });
  });

  describe('Session of the PWA (issue 0293)', () => {
    beforeEach(() => {
      auth.user.set(null);
      auth.ensureSession.mockResolvedValue(false);
    });

    it('starts the OIDC flow and comes back to the same request', async () => {
      await open();
      await answer(request());
      expect(auth.rememberReturnUrl).toHaveBeenCalledExactlyOnceWith('/consent?requestId=ticket%2Fa');
      expect(auth.beginAuthorize).toHaveBeenCalledOnce();
    });

    it('does not loop: back without a Session it explains it, and «Denegar» still works', async () => {
      sessionStorage.setItem('dc.consent.signin', 'ticket/a');
      await open();
      await answer(request());
      expect(auth.beginAuthorize).not.toHaveBeenCalled();
      expect(one('consent-session')?.textContent).toContain('No se ha podido iniciar tu Sesión');
      expect(one('scope-add-folder')).toBeNull();
      await click('consent-deny');
      backend.expectOne('/api/auth/consent').flush({ redirectUri: REDIRECT });
    });

    it('lets deny while the Session is being restored', async () => {
      auth.ensureSession.mockReturnValue(new Promise(() => undefined));
      await open();
      await answer(request());
      expect(approve().disabled).toBe(true);
      await click('consent-deny');
      backend.expectOne('/api/auth/consent').flush({ redirectUri: REDIRECT });
    });

    it('with the Session of somebody else, explains it and only lets deny', async () => {
      auth.user.set({ id: 'u-luis', userName: 'luis' });
      auth.ensureSession.mockResolvedValue(true);
      await open();
      await answer(request('x', ['openid'], grant()));
      const message = one('consent-session')?.textContent ?? '';
      expect(message).toContain('ana');
      expect(message).toContain('luis');
      expect(one('scope-add-folder')).toBeNull();
      expect(approve().disabled).toBe(true);
      expect(auth.beginAuthorize).not.toHaveBeenCalled();
      await click('consent-deny');
      backend.expectOne('/api/auth/consent').flush({ redirectUri: REDIRECT });
    });
  });

  it('closes the dialogs when the Session ends, as the shell does (mid-epic review)', async () => {
    await open();
    await answer(request());
    const dialog = TestBed.inject(Dialog);
    // Stands for the folder picker, which shows the folders of one person.
    dialog.open(PickerStub, { disableClose: true });
    expect(dialog.openDialogs).toHaveLength(1);
    for (const [gone] of auth.onPersonGone.mock.calls) gone();
    await settle(harness.fixture);
    expect(dialog.openDialogs).toHaveLength(0);
  });

  describe('when the person is gone', () => {
    const LUIS = { id: 'u-luis', userName: 'luis' };
    const URL_GET = '/api/auth/consent/ticket%2Fa';

    async function openAsAna() {
      await open();
      await answer(request('x', ['openid'], grant()));
      await permissions('n-docs', ['read', 'token.issue']);
    }

    async function gone(next: { id: string; userName: string } | null) {
      auth.user.set(next);
      for (const [listener] of auth.onPersonGone.mock.calls) listener();
      await settle(harness.fixture);
    }

    function nothingOfAna() {
      expect(folders()).toEqual([]);
      expect(one('consent-current-grant')).toBeNull();
      expect(element().textContent).not.toContain('Casa/Docs');
      expect(element().textContent).not.toContain('cuenta de ana');
    }

    it('drops what came from them when the Session ends, and keeps what the application asks', async () => {
      await openAsAna();
      await gone(null);
      nothingOfAna();
      expect(one('consent-client-id')?.textContent).toContain('c-1');
      expect(box('read')?.checked).toBe(false);
      expect(approve().disabled).toBe(true);
    });

    it('starts over for who comes next, with their own grant', async () => {
      await openAsAna();
      await gone(LUIS);
      nothingOfAna();
      const own = { existingGrant: { version: 1, scopeNodeIds: ['n-luis'], scopeActions: ['write'], requireOutOfBandApproval: true, nodes: [{ id: 'n-luis', name: 'Mías', path: 'Luis/Mías' }] } };
      await answer({ ...request('x', ['openid'], own), user: LUIS });
      await permissions('n-luis', ['write', 'token.issue']);
      expect(folders()).toHaveLength(1);
      expect(folders()[0]).toContain('Luis/Mías');
      expect(box('write')?.checked).toBe(true);
      expect(box('read')?.checked).toBe(false);
    });

    it('ignores an answer to their decision that arrives late', async () => {
      await openAsAna();
      const call = await post();
      await gone(null);
      call.flush({ redirectUri: REDIRECT });
      await settle(harness.fixture);
      expect(location.assign).not.toHaveBeenCalled();
    });

    it('ignores a reload of their grant that arrives late', async () => {
      await openAsAna();
      (await post()).flush({ code: 'grant_version_mismatch' }, { status: 412, statusText: '412' });
      await settle(harness.fixture);
      const reload = backend.expectOne(URL_GET);
      await gone(null);
      reload.flush(request('x', ['openid'], grant()));
      await settle(harness.fixture);
      nothingOfAna();
      expect(one('consent-current-grant')).toBeNull();
    });
  });
});
