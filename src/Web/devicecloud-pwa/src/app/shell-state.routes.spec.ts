import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { App } from './app';
import { appRoutes, routes } from './app.routes';
import { AuthService } from './core/auth/auth.service';
import { NativeSignIn } from './core/auth/native-sign-in';
import { SetupStatusService } from './core/auth/setup-status.service';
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
    expect(paths(native)).toEqual(['setup/server', ...routes.map((route) => route.path)]);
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
        { provide: AuthService, useValue: {} },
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
});

