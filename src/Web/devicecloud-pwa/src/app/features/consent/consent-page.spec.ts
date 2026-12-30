import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { authInterceptor } from '../../core/auth/auth.interceptor';
import { AuthService } from '../../core/auth/auth.service';
import { BROWSER_LOCATION } from '../../core/browser';
import { settle, text } from '../form-testing';
import { ConsentPage } from './consent-page';

const REDIRECT = '/connect/authorize?client_id=c-1&dc_consent=ticket';

function request(displayName = 'Claude Desktop', scopes = ['openid', 'offline_access', 'dc.api']) {
  return { client: { clientId: 'c-1', displayName, redirectHost: '127.0.0.1' }, scopes };
}

describe('ConsentPage', () => {
  let backend: HttpTestingController;
  let auth: Record<
    'accessToken' | 'ensureSession' | 'refresh' | 'handleUnauthenticated' | 'beginAuthorize',
    ReturnType<typeof vi.fn>
  >;
  let location: { assign: ReturnType<typeof vi.fn> };
  let harness: RouterTestingHarness;

  beforeEach(() => {
    auth = {
      accessToken: vi.fn().mockReturnValue('token-of-the-pwa'),
      ensureSession: vi.fn().mockResolvedValue(true),
      refresh: vi.fn().mockResolvedValue(true),
      handleUnauthenticated: vi.fn(),
      beginAuthorize: vi.fn(),
    };
    location = { assign: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'consent', component: ConsentPage }]),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: auth },
        { provide: BROWSER_LOCATION, useValue: location },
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
    expect(auth.ensureSession).not.toHaveBeenCalled();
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
    expect(element().textContent).toContain(
      'no podrá compartir, administrar, emitir Tokens ni gestionar usuarios',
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
    expect(one('consent-client-name')?.textContent?.trim()).toBe('evil ' + 'n'.repeat(75) + '…');
  });

  it('does not give the initial focus to «Aprobar»', async () => {
    await open();
    await answer(request());
    const buttons = [...element().querySelectorAll('button')].map((b) => b.textContent?.trim());
    expect(buttons).toEqual(['Denegar', 'Aprobar']);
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
      await click(button);
      const post = backend.expectOne('/api/auth/consent');
      expect(post.request.method).toBe('POST');
      expect(post.request.body).toEqual({ requestId: 'ticket/a', approve });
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
        await click('consent-approve');
        backend
          .expectOne('/api/auth/consent')
          .flush({ code: 'consent_request_invalid' }, { status, statusText: 'Bad Request' });
        await settle(harness.fixture);
      }
      expect(one('consent-error')?.textContent).toContain(
        'Esta solicitud de acceso no es válida o ha caducado',
      );
      expect(one('consent-approve')).toBeNull();
      expect(one('consent-deny')).toBeNull();
    },
  );

  it('shows the same message without a requestId, and asks for nothing', async () => {
    await open('/consent');
    await settle(harness.fixture);
    expect(one('consent-error')?.textContent).toContain(
      'Esta solicitud de acceso no es válida o ha caducado',
    );
  });

  it('keeps the buttons to retry after a failure that is not of the request', async () => {
    await open();
    await answer(request());
    await click('consent-approve');
    backend.expectOne('/api/auth/consent').flush({}, { status: 500, statusText: 'Error' });
    await settle(harness.fixture);
    expect(element().querySelector('[role="alert"]')?.textContent).toContain('Algo ha fallado');
    await click('consent-approve');
    backend.expectOne('/api/auth/consent').flush({ redirectUri: REDIRECT });
    await settle(harness.fixture);
    expect(location.assign).toHaveBeenCalledExactlyOnceWith(REDIRECT);
  });
});
