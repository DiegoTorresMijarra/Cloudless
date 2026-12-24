import { HttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { appConfig, serviceWorkerEnabled } from '../../app.config';
import { BROWSER_SHELL, ShellState } from '../../shared/native/shell';
import { AuthService } from '../auth/auth.service';

const SERVER = 'https://nas.local:8443';
const native: ShellState = { native: true, apiBaseUrl: SERVER, serverUrls: [SERVER], appVersion: '1.0.0', configured: true, failure: null };

/** The interceptors of the application, as `appConfig` chains them (issue 0244). */
describe('calls to the configured server', () => {
  async function call(shell: ShellState, url: string) {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        ...appConfig(shell).providers,
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { getValidAccessToken: () => Promise.resolve('at') } },
      ],
    });
    TestBed.inject(HttpClient).get(url).subscribe();
    await new Promise((resolve) => setTimeout(resolve));
    const [request] = TestBed.inject(HttpTestingController).match(() => true);
    return { url: request.request.url, bearer: request.request.headers.get('Authorization') };
  }

  it.each([
    ['/api/me', `${SERVER}/api/me`, 'Bearer at'],
    ['/connect/token', `${SERVER}/connect/token`, null],
    ['/.well-known/jwks', `${SERVER}/.well-known/jwks`, null],
    [`${SERVER}/api/content/t1`, `${SERVER}/api/content/t1`, 'Bearer at'],
    ['/main.js', '/main.js', null],
    ['https://nas.local:8443.evil.example/api/me', 'https://nas.local:8443.evil.example/api/me', null],
    ['https://nas.local/api/me', 'https://nas.local/api/me', null],
    ['http://nas.local:8443/api/me', 'http://nas.local:8443/api/me', null],
    ['//evil.example/api/me', '//evil.example/api/me', null],
  ])('in the app, %s', async (url, sent, bearer) => {
    expect(await call(native, url)).toEqual({ url: sent, bearer });
  });

  it('in the browser nothing changes', async () => {
    expect(await call(BROWSER_SHELL, '/api/me')).toEqual({ url: '/api/me', bearer: 'Bearer at' });
    expect((await call(BROWSER_SHELL, '/connect/token')).url).toBe('/connect/token');
  });

  it('registers no service worker in the app', () => {
    expect(serviceWorkerEnabled(native, false)).toBe(false);
    expect(serviceWorkerEnabled(BROWSER_SHELL, false)).toBe(true);
    expect(serviceWorkerEnabled(BROWSER_SHELL, true)).toBe(false);
  });
});
