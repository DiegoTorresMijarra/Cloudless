import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { App } from './app';
import { appRoutes, routes } from './app.routes';
import { AuthService } from './core/auth/auth.service';
import { NativeSignIn } from './core/auth/native-sign-in';
import { SetupStatusService } from './core/auth/setup-status.service';
import { settle } from './features/form-testing';
import { BROWSER_SHELL, DEVICE_CLOUD_BACKUP, SHELL, ShellState } from './shared/native/shell';

const native: ShellState = { ...BROWSER_SHELL, native: true, apiBaseUrl: 'https://nas.local' };

describe('routes of the start (issue 0244)', () => {
  const paths = (shell: ShellState) => appRoutes(shell).map((route) => route.path);

  it('in the browser are those of the application, without /setup/server', () => {
    expect(appRoutes(BROWSER_SHELL)).toBe(routes);
    expect(paths(BROWSER_SHELL)).not.toContain('setup/server');
  });

  it('without a server only offer /setup/server', () => {
    expect(appRoutes({ ...native, apiBaseUrl: '', configured: false })).toMatchObject([
      { path: 'setup/server' },
      { path: '**', redirectTo: 'setup/server' },
    ]);
  });

  it('in the configured app add /setup/server', () => {
    expect(paths(native)).toEqual(['setup/server', 'setup/server/unlink', ...routes.map((route) => route.path)]);
  });

  it('load nothing when the start failed', () => {
    expect(paths({ ...native, failure: 'unknown' })).toEqual(['**']);
  });

  it('show the error screen instead of the router', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: SHELL, useValue: { ...native, failure: 'bridge_unsupported' } }] });
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('router-outlet')).toBeNull();
    expect(element.textContent).toContain('Android System WebView');
  });

  it('reach the server screen from the login of the configured app', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter(appRoutes(native)),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: SHELL, useValue: { ...native, serverUrls: ['https://nas.local'] } },
        { provide: DEVICE_CLOUD_BACKUP, useValue: {} },
        { provide: AuthService, useValue: { user: () => null } },
        { provide: NativeSignIn, useValue: {} },
        { provide: SetupStatusService, useValue: { setupRequired: async () => false } },
      ],
    });
    const harness = await RouterTestingHarness.create('/login');
    const element = harness.fixture.nativeElement as HTMLElement;
    element.querySelector<HTMLAnchorElement>('a[href="/setup/server"]')!.click();
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/setup/server');
    expect(element.querySelector('#server-url, input[formControlName=url]')).not.toBeNull();
  });

  it('unlink a linked phone and get back to the server screen without a Session or any request (Q148.2)', async () => {
    const bridge = {
      configureServer: vi.fn(async () => Promise.reject(Object.assign(new Error('x'), { code: 'server_change_requires_unlink' }))),
      getDeviceStatus: vi.fn(async () => ({ credentialState: 'active', deviceId: 'd1', jobs: [] })),
      unlink: vi.fn(async () => undefined),
    };
    const ensureSession = vi.fn(async () => false);
    const setupRequired = vi.fn(async () => false);
    TestBed.configureTestingModule({
      providers: [
        provideRouter(appRoutes(native)),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: SHELL, useValue: { ...native, serverUrls: ['https://nas.local'] } },
        { provide: DEVICE_CLOUD_BACKUP, useValue: bridge },
        { provide: AuthService, useValue: { user: () => null, ensureSession, rememberReturnUrl: vi.fn() } },
        { provide: SetupStatusService, useValue: { setupRequired } },
      ],
    });
    const harness = await RouterTestingHarness.create('/setup/server');
    const element = harness.fixture.nativeElement as HTMLElement;
    element.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
    element.querySelector<HTMLAnchorElement>('a[href$="/unlink"]')!.click();
    await settle(harness.fixture);
    expect(TestBed.inject(Router).url).toBe('/setup/server/unlink');
    element.querySelector('button')!.click();
    await settle(harness.fixture);
    expect(bridge.unlink).toHaveBeenCalledWith({ mode: 'local' });
    expect(TestBed.inject(Router).url).toBe('/setup/server');
    expect(element.textContent).toContain('Este móvil ya no está vinculado');
    expect(document.activeElement).toBe(element.querySelector('h1'));
    expect(ensureSession).not.toHaveBeenCalled();
    expect(setupRequired).not.toHaveBeenCalled();
    TestBed.inject(HttpTestingController).verify();
  });
});
