import { NativeSignIn, SignInResult } from '../../core/auth/native-sign-in';
import { BROWSER_SHELL, SHELL } from '../../shared/native/shell';
import { Router } from '@angular/router';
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

  it('offers no change of server in the browser', async () => {
    const harness = await RouterTestingHarness.create('/login');
    expect((harness.fixture.nativeElement as HTMLElement).querySelector('a[href="/setup/server"]')).toBeNull();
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

describe('LoginPage in the Android app (issue 0245)', () => {
  let signIn: ReturnType<typeof vi.fn>;
  let location: { assign: ReturnType<typeof vi.fn>; hash: () => string; clearHash: () => void };

  beforeEach(() => {
    signIn = vi.fn();
    location = { assign: vi.fn(), hash: () => '', clearHash: () => undefined };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'login', component: LoginPage },
          { path: 'files', component: LoginPage },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: SHELL, useValue: { ...BROWSER_SHELL, native: true } },
        { provide: AuthService, useValue: {} },
        { provide: NativeSignIn, useValue: { signIn } },
        { provide: BROWSER_LOCATION, useValue: location },
      ],
    });
  });

  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function open(url = '/login') {
    const fixture = (await RouterTestingHarness.create(url)).fixture;
    const element = fixture.nativeElement as HTMLElement;
    const button = () => {
      const found = Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Iniciar sesión');
      expect(found, 'button «Iniciar sesión»').toBeDefined();
      return found!;
    };
    return { fixture, element, button };
  }

  it('offers to change the server (issue 0244)', async () => {
    const { element } = await open();
    expect(element.querySelector('a[href="/setup/server"]')?.textContent?.trim()).toBe('Cambiar de servidor');
  });

  it('asks for no password: the isolated screen does', async () => {
    const { element, button } = await open('/login?request=' + encodeURIComponent('/connect/authorize?x=1'));
    expect(element.querySelector('input')).toBeNull();
    expect(button()).toBeDefined();
    expect(location.assign).not.toHaveBeenCalled();
  });

  it('is busy while the screen is open and goes to the route once signed in', async () => {
    let finish!: (result: SignInResult) => void;
    signIn.mockReturnValue(new Promise<SignInResult>((resolve) => (finish = resolve)));
    const { fixture, button } = await open();
    button().click();
    fixture.detectChanges();
    expect(signIn).toHaveBeenCalledTimes(1);
    expect(button().disabled).toBe(true);
    finish({ outcome: 'signed_in', target: '/files' });
    await settle(fixture);
    expect(TestBed.inject(Router).url).toBe('/files');
  });

  it('shows no error after cancelling and lets the user try again', async () => {
    signIn.mockResolvedValue({ outcome: 'cancelled' });
    const { fixture, element, button } = await open();
    button().click();
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')).toBeNull();
    expect(button().disabled).toBe(false);
  });

  it('shows why the sign in failed', async () => {
    signIn.mockResolvedValue({ outcome: 'failed', message: { text: 'No se pudo iniciar sesión. Vuelve a intentarlo', details: [] } });
    const { fixture, button } = await open();
    button().click();
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBe('No se pudo iniciar sesión. Vuelve a intentarlo');
  });
});
