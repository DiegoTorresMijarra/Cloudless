import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { BROWSER_LOCATION } from '../../core/browser';
import { NoticeService } from '../../core/notice/notice.service';
import { settle, submit, text, type } from '../form-testing';
import { LoginPage } from './login-page';

describe('LoginPage', () => {
  let backend: HttpTestingController;
  let auth: { beginAuthorize: ReturnType<typeof vi.fn> };
  let location: { assign: ReturnType<typeof vi.fn>; hash: () => string; clearHash: () => void };

  beforeEach(() => {
    auth = { beginAuthorize: vi.fn() };
    location = { assign: vi.fn(), hash: () => '', clearHash: () => undefined };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'login', component: LoginPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: auth },
        { provide: BROWSER_LOCATION, useValue: location },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  async function signIn(url = '/login') {
    const harness = await RouterTestingHarness.create(url);
    const fixture = harness.fixture;
    type(fixture, '#login-username', 'ana');
    type(fixture, '#login-password', 'una contraseña larga');
    submit(fixture);
    const request = backend.expectOne('/api/auth/login');
    expect(request.request.body).toEqual({ userName: 'ana', password: 'una contraseña larga' });
    return { fixture, request };
  }

  it('shows «Usuario o contraseña incorrectos» on wrong credentials', async () => {
    const { fixture, request } = await signIn();
    request.flush({ code: 'invalid_credentials' }, { status: 401, statusText: 'Unauthorized' });
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBe('Usuario o contraseña incorrectos');
    expect(auth.beginAuthorize).not.toHaveBeenCalled();
  });

  it('starts the authorization once the credentials are accepted', async () => {
    const { fixture, request } = await signIn();
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(auth.beginAuthorize).toHaveBeenCalledTimes(1);
    expect(location.assign).not.toHaveBeenCalled();
  });

  it('resumes the authorization request that sent the user here', async () => {
    const pending = '/connect/authorize?client_id=devicecloud-pwa&state=abc';
    const { fixture, request } = await signIn(`/login?request=${encodeURIComponent(pending)}`);
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(location.assign).toHaveBeenCalledWith(pending);
    expect(auth.beginAuthorize).not.toHaveBeenCalled();
  });

  it('ignores a request parameter that points elsewhere', async () => {
    const { fixture, request } = await signIn(`/login?request=${encodeURIComponent('https://evil.example/connect/authorize')}`);
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(location.assign).not.toHaveBeenCalled();
    expect(auth.beginAuthorize).toHaveBeenCalledTimes(1);
  });

  it('shows the pending notice (for example after the first start)', async () => {
    TestBed.inject(NoticeService).show('La instalación está lista. Inicia sesión con tu cuenta.');
    const harness = await RouterTestingHarness.create('/login');
    expect(text(harness.fixture, '[role="status"]')).toBe('La instalación está lista. Inicia sesión con tu cuenta.');
  });

  it('labels every field', async () => {
    const harness = await RouterTestingHarness.create('/login');
    const root = harness.fixture.nativeElement as HTMLElement;
    for (const input of Array.from(root.querySelectorAll('input'))) {
      expect(root.querySelector(`label[for="${input.id}"]`)).not.toBeNull();
    }
    expect(root.querySelector('input[autocomplete="username"]')).not.toBeNull();
    expect(root.querySelector('input[type="password"][autocomplete="current-password"]')).not.toBeNull();
  });
});
