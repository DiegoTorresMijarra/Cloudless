import { BROWSER_SHELL, SHELL, ShellState } from '../../shared/native/shell';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Dialog } from '@angular/cdk/dialog';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { OidcSecurityService } from 'angular-auth-oidc-client';
import { of } from 'rxjs';
import { Me } from '../../shared/api/identity-api';
import { FakeChannelHub, MemoryStorage, flush } from './auth-testing';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { closeDialogsOnSignOut } from '../../shared/ui/close-dialogs-on-sign-out';
import { AUTH_LOCKS, AUTH_TIMINGS, AuthService } from './auth.service';
import { InProcessLockManager } from './refresh-coordinator';
import { AUTH_CONFIG_ID, DeviceCloudSecurityStorage } from './security-storage';

@Component({ template: '' })
class Blank {}

const ana: Me = { id: 'u1', userName: 'ana', displayName: 'Ana Pérez', role: 'user', principalType: 'user' };

function session(accessToken: string, refreshToken: string, expiresAt = Date.now() + 600_000) {
  return JSON.stringify({
    authzData: accessToken,
    access_token_expires_at: expiresAt,
    authnResult: { id_token: 'id', refresh_token: refreshToken, access_token: accessToken },
  });
}

describe('AuthService', () => {
  let local: MemoryStorage;
  let hub: FakeChannelHub;
  let storage: DeviceCloudSecurityStorage;
  let oidc: {
    authorize: ReturnType<typeof vi.fn>;
    checkAuth: ReturnType<typeof vi.fn>;
    logoffLocal: ReturnType<typeof vi.fn>;
  };
  let backend: HttpTestingController;
  let service: AuthService;
  let router: Router;

  let shell: { -readonly [K in keyof ShellState]: ShellState[K] };

  beforeEach(async () => {
    shell = { ...BROWSER_SHELL };
    sessionStorage.clear();
    local = new MemoryStorage();
    hub = new FakeChannelHub();
    storage = new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel());
    oidc = {
      authorize: vi.fn(),
      checkAuth: vi.fn(() => {
        storage.write(AUTH_CONFIG_ID, session('at-login', 'rt-login'));
        return of({ isAuthenticated: true });
      }),
      logoffLocal: vi.fn(),
    };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'login', component: Blank },
          { path: 'account', component: Blank },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: SHELL, useValue: shell },
        { provide: OidcSecurityService, useValue: oidc },
        { provide: DeviceCloudSecurityStorage, useValue: storage },
        { provide: AUTH_LOCKS, useValue: new InProcessLockManager() },
        { provide: AUTH_TIMINGS, useValue: { tabAnswerMs: 20, otherTabRefreshMs: 20 } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    service = TestBed.inject(AuthService);
    router = TestBed.inject(Router);
    await router.navigateByUrl('/account');
  });

  afterEach(() => backend.verify());

  /** The refresh grant at the token endpoint (pwa.md section 4): answered with a rotated refresh token. */
  /** The request to that URL, whenever the timers before it are done: under load they take longer. */
  async function requestTo(url: string) {
    let found: TestRequest[] = [];
    await vi.waitFor(() => {
      found = backend.match(url);
      expect(found).toHaveLength(1);
    });
    return found[0]!;
  }

  async function answerRefresh(refreshToken: string) {
    // Before redeeming, the tab asks the other tabs twice (on restore and inside the lock): 2 x tabAnswerMs.
    const request = await requestTo('/connect/token');
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Content-Type')).toBe('application/x-www-form-urlencoded');
    expect(request.request.headers.get('ngsw-bypass')).toBe('true');
    const body = new URLSearchParams(request.request.body as string);
    expect(Object.fromEntries(body)).toEqual({
      grant_type: 'refresh_token',
      client_id: 'devicecloud-pwa',
      refresh_token: refreshToken,
    });
    request.flush({ access_token: 'at-new', refresh_token: 'rt-new', id_token: 'id-new', expires_in: 900, token_type: 'Bearer' });
  }

  async function answerMe(user: Me = ana) {
    (await requestTo('/api/me')).flush(user);
  }

  it('reuses a valid access token and loads the user', async () => {
    storage.write(AUTH_CONFIG_ID, session('at-1', 'rt-1'));
    const result = service.ensureSession();
    await answerMe();
    await expect(result).resolves.toBe(true);
    expect(service.user()?.displayName).toBe('Ana Pérez');
    backend.expectNone('/connect/token');
  });

  it('takes the access token of another tab before refreshing', async () => {
    const other = new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel());
    other.write(AUTH_CONFIG_ID, session('at-other', 'rt-1'));
    await flush();
    const fresh = new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel());
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: OidcSecurityService, useValue: oidc },
        { provide: DeviceCloudSecurityStorage, useValue: fresh },
        { provide: AUTH_LOCKS, useValue: new InProcessLockManager() },
        { provide: AUTH_TIMINGS, useValue: { tabAnswerMs: 100, otherTabRefreshMs: 20 } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    const result = TestBed.inject(AuthService).ensureSession();
    await flush(30);
    const me = backend.expectOne('/api/me');
    me.flush(ana);
    await expect(result).resolves.toBe(true);
    expect(fresh.accessToken()?.value).toBe('at-other');
    backend.expectNone('/connect/token');
  });

  it('refreshes when only the refresh token is left (a reload)', async () => {
    local.setItem('dc.auth.dc', JSON.stringify({ authnResult: { id_token: 'id', refresh_token: 'rt-1' } }));
    const before = Date.now();
    const result = service.ensureSession();
    await answerRefresh('rt-1');
    await answerMe();
    await expect(result).resolves.toBe(true);
    expect(storage.accessToken()?.value).toBe('at-new');
    expect(storage.accessToken()!.expiresAt).toBeGreaterThanOrEqual(before + 900_000);
    expect(storage.refreshToken()).toBe('rt-new');
    // The access token never reaches localStorage.
    expect(local.getItem('dc.auth.dc')).not.toContain('at-new');
  });

  it('refreshes without ngsw-bypass in the Android app, whose CORS does not allow it (identity.md section 14.2)', async () => {
    local.setItem('dc.auth.dc', JSON.stringify({ authnResult: { id_token: 'id', refresh_token: 'rt-1' } }));
    shell.native = true;

    const restored = service.ensureSession();
    const request = await requestTo('/connect/token');
    request.flush({ error: 'invalid_grant' }, { status: 400, statusText: 'Bad Request' });
    await restored;
    expect(request.request.headers.has('ngsw-bypass')).toBe(false);
  });

  it('has no session when the server rejects the refresh token', async () => {
    local.setItem('dc.auth.dc', JSON.stringify({ authnResult: { id_token: 'id', refresh_token: 'rt-1' } }));
    const result = service.ensureSession();
    (await requestTo('/connect/token')).flush({ error: 'invalid_grant' }, { status: 400, statusText: 'Bad Request' });
    await expect(result).resolves.toBe(false);
    expect(storage.accessToken()).toBeNull();
  });

  it('has no session without tokens', async () => {
    await expect(service.ensureSession()).resolves.toBe(false);
    backend.expectNone('/connect/token');
  });

  it('refreshes an expired access token before using it', async () => {
    storage.write(AUTH_CONFIG_ID, session('at-old', 'rt-1', Date.now() - 1000));
    const token = service.getValidAccessToken();
    await answerRefresh('rt-1');
    await expect(token).resolves.toBe('at-new');
  });

  it('starts the authorization request', () => {
    service.beginAuthorize();
    expect(oidc.authorize).toHaveBeenCalledWith(AUTH_CONFIG_ID);
  });

  it('completes the callback and returns to the remembered route', async () => {
    service.rememberReturnUrl('/account');
    const result = service.completeCallback();
    await answerMe();
    await expect(result).resolves.toBe('/account');
    expect(service.user()?.userName).toBe('ana');
  });

  it('goes home after the callback when nothing was remembered', async () => {
    const result = service.completeCallback();
    await answerMe();
    await expect(result).resolves.toBe('/');
  });

  it('never returns to another origin', async () => {
    service.rememberReturnUrl('//evil.example/steal');
    const result = service.completeCallback();
    await answerMe();
    await expect(result).resolves.toBe('/');
  });

  it('reports a failed callback', async () => {
    oidc.checkAuth.mockReturnValue(of({ isAuthenticated: false, errorMessage: 'login_required' }));
    await expect(service.completeCallback()).resolves.toBeNull();
  });

  it('signs out: revokes the Session, forgets every token, tells the other tabs and goes to /login', async () => {
    storage.write(AUTH_CONFIG_ID, session('at-1', 'rt-1'));
    const ensured = service.ensureSession();
    await answerMe();
    await ensured;

    const done = service.logout();
    await flush();
    backend.expectOne((r) => r.method === 'POST' && r.url === '/api/auth/logout').flush(null, { status: 204, statusText: 'No Content' });
    await done;

    expect(oidc.logoffLocal).toHaveBeenCalledWith(AUTH_CONFIG_ID);
    expect(service.user()).toBeNull();
    expect(storage.accessToken()).toBeNull();
    expect(storage.refreshToken()).toBeNull();
    expect(hub.sent).toContainEqual({ type: 'signed-out' });
    expect(router.url).toBe('/login');
  });

  it('signs out locally even if the server cannot be reached', async () => {
    storage.write(AUTH_CONFIG_ID, session('at-1', 'rt-1'));
    const done = service.logout();
    await flush();
    backend.expectOne('/api/auth/logout').error(new ProgressEvent('error'));
    await done;
    expect(storage.refreshToken()).toBeNull();
    expect(router.url).toBe('/login');
  });

  it('follows a sign out of another tab', async () => {
    storage.write(AUTH_CONFIG_ID, session('at-1', 'rt-1'));
    const ensured = service.ensureSession();
    await answerMe();
    await ensured;

    const other = new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel());
    other.announceSignOut();
    await flush(10);

    expect(service.user()).toBeNull();
    expect(router.url).toBe('/login');
  });

  it('keeps the route when the session ends on its own', async () => {
    service.handleUnauthenticated();
    await flush();
    expect(router.url).toBe('/login');
    const result = service.completeCallback();
    await answerMe();
    await expect(result).resolves.toBe('/account');
  });

  it('knows whether the user can administer', async () => {
    storage.write(AUTH_CONFIG_ID, session('at-1', 'rt-1'));
    const ensured = service.ensureSession();
    await answerMe({ ...ana, role: 'admin' });
    await ensured;
    expect(service.isAdmin()).toBe(true);
  });

  describe('open dialogs when the Session ends (final review of E5)', () => {
    async function signedIn() {
      storage.write(AUTH_CONFIG_ID, session('at-1', 'rt-1'));
      const ensured = service.ensureSession();
      await answerMe();
      await ensured;
      // As the frame of the pages with a Session does.
      TestBed.runInInjectionContext(closeDialogsOnSignOut);
    }

    function openBoth() {
      const dialogs = TestBed.inject(AppDialogs);
      const answer = dialogs.confirm({ title: 'T', message: 'M', confirmLabel: 'Sí' });
      // Like the one time link, it cannot be closed by Escape or a click outside.
      void dialogs.showOneTimeLink({ title: 'T', label: 'L', url: 'https://nas/secreto', expiresAt: '2026-12-08T10:00:00Z' });
      return answer;
    }

    const openDialogs = () => TestBed.inject(Dialog).openDialogs.length;

    afterEach(() => TestBed.inject(Dialog).closeAll());

    it('closes them all on a sign out of another tab, and who waited gets a cancel', async () => {
      await signedIn();
      const answer = openBoth();
      expect(openDialogs()).toBe(2);

      new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel()).announceSignOut();
      await flush(10);

      expect(openDialogs()).toBe(0);
      await expect(answer).resolves.toBe(false);
    });

    it('closes them when the server ends the Session', async () => {
      await signedIn();
      void openBoth();
      service.handleUnauthenticated();
      expect(openDialogs()).toBe(0);
    });

    it('closes them when another person takes the tab', async () => {
      await signedIn();
      void openBoth();
      const done = service.completeCallback();
      await answerMe({ ...ana, id: 'u2', userName: 'bea' });
      await done;
      expect(openDialogs()).toBe(0);
    });

    it('leaves them when the same person is read again', async () => {
      await signedIn();
      void openBoth();
      const done = service.completeCallback();
      await answerMe();
      await done;
      expect(openDialogs()).toBe(2);
    });
  });

  describe('in the Android app (issue 0245)', () => {
    it('redeems the refresh token with the client of the app', async () => {
      shell.native = true;
      storage.write(AUTH_CONFIG_ID, session('old', 'rt-1', Date.now() - 1000));
      const token = service.getValidAccessToken();
      const request = await requestTo('/connect/token');
      expect(new URLSearchParams(request.request.body as string).get('client_id')).toBe('devicecloud-android');
      expect(request.request.headers.has('ngsw-bypass')).toBe(false);
      request.flush({ access_token: 'new', expires_in: 600, refresh_token: 'rt-2' });
      expect(await token).toBe('new');
    });

    it('exchanges the callback URL it is given, not the one of the page', async () => {
      const url = 'https://app.devicecloud.invalid/oauth/callback?code=c&state=s';
      const done = service.completeCallback(url);
      await flush();
      backend.expectOne('/api/me').flush(ana);
      expect(await done).toBe('/');
      expect(oidc.checkAuth).toHaveBeenCalledWith(url, AUTH_CONFIG_ID);
    });

    it('signing out without network still forgets every token', async () => {
      shell.native = true;
      storage.write(AUTH_CONFIG_ID, session('at', 'rt-1'));
      const done = service.logout();
      await flush();
      backend.expectOne('/api/auth/logout').error(new ProgressEvent('error'));
      await done;
      expect(storage.refreshToken()).toBeNull();
      expect(storage.accessToken()).toBeNull();
      expect(router.url).toBe('/login');
    });
  });
});
