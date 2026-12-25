import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { settle } from '../features/form-testing';
import { BROWSER_SHELL, SHELL, ShellState } from '../shared/native/shell';
import { AppVersionNotice } from './app-version-notice';

const native: ShellState = { ...BROWSER_SHELL, native: true, apiBaseUrl: 'https://nas.local', appVersion: '1.2.0' };

describe('version notice of the app (issue 0244)', () => {
  async function render(shell: ShellState) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting(), { provide: SHELL, useValue: shell }] });
    const fixture = TestBed.createComponent(AppVersionNotice);
    await settle(fixture);
    return fixture;
  }

  it.each([
    ['1.3.0', 'Actualiza la app'],
    ['1.1.0', 'El servidor tiene una versión anterior: algunas funciones pueden fallar'],
    ['1.2.0', ''],
  ])('server %s -> «%s»', async (version, expected) => {
    const fixture = await render(native);
    TestBed.inject(HttpTestingController).expectOne('/api/agent-releases').flush({ version, publishedAt: null, packages: [], signingPublicKey: null });
    await settle(fixture);
    expect((fixture.nativeElement as HTMLElement).textContent!.trim()).toBe(expected);
  });

  it('says nothing when the catalog fails', async () => {
    const fixture = await render(native);
    TestBed.inject(HttpTestingController).expectOne('/api/agent-releases').flush(null, { status: 503, statusText: 'x' });
    await settle(fixture);
    expect((fixture.nativeElement as HTMLElement).textContent!.trim()).toBe('');
  });

  it('leaves «Este móvil» to what the phone says', async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([{ path: '**', children: [] }]), provideHttpClient(), provideHttpClientTesting(), { provide: SHELL, useValue: native }],
    });
    const router = TestBed.inject(Router);
    await router.navigateByUrl('/files');
    const fixture = TestBed.createComponent(AppVersionNotice);
    await settle(fixture);
    TestBed.inject(HttpTestingController).expectOne('/api/agent-releases').flush({ version: '1.3.0', publishedAt: null, packages: [], signingPublicKey: null });
    await settle(fixture);
    const shown = () => (fixture.nativeElement as HTMLElement).textContent!.trim();
    expect(shown()).toBe('Actualiza la app');
    await router.navigateByUrl('/this-device');
    await settle(fixture);
    expect(shown()).toBe('');
    await router.navigateByUrl('/this-device/unlink');
    await settle(fixture);
    expect(shown()).toBe('Actualiza la app');
  });

  it('asks nothing in the browser', async () => {
    await render(BROWSER_SHELL);
    TestBed.inject(HttpTestingController).verify();
  });
});
