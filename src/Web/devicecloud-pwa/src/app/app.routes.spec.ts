import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { appRoutes, routes } from './app.routes';
import { BROWSER_SHELL, ShellState } from './shared/native/shell';
import { AuthService } from './core/auth/auth.service';
import { SetupStatusService } from './core/auth/setup-status.service';
import { NoticeService } from './core/notice/notice.service';
import { Me } from './shared/api/identity-api';

describe('routes (issue 0153)', () => {
  const user = signal<Me | null>(null);

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter(routes),
        { provide: AuthService, useValue: { user, ensureSession: async () => true, rememberReturnUrl: () => undefined } },
        { provide: SetupStatusService, useValue: { setupRequired: async () => false } },
      ],
    });
  });

  async function visit(role: Me['role'], url: string): Promise<string> {
    user.set({ id: 'u1', userName: 'u', displayName: 'U', role, principalType: 'user' });
    const router = TestBed.inject(Router);
    await router.navigateByUrl(url);
    return router.url;
  }

  const installationPages = ['/admin/settings', '/admin/health', '/admin/oauth-clients'];
  const adminPages = ['/admin/quotas', '/admin/audit'];

  it('sends / to /files', async () => {
    expect(await visit('user', '/')).toBe('/files');
  });

  it.each([...adminPages, ...installationPages])('sends a user from %s to /files with a notice', async (url) => {
    expect(await visit('user', url)).toBe('/files');
    expect(TestBed.inject(NoticeService).message()).toBe('No tienes permiso para ver esta página');
  });

  it.each(installationPages)('keeps an admin out of %s', async (url) => {
    expect(await visit('admin', url)).toBe('/files');
  });

  it.each(adminPages)('lets an admin into %s', async (url) => {
    expect(await visit('admin', url)).toBe(url);
  });

  it.each([...adminPages, ...installationPages])('lets the superadmin into %s', async (url) => {
    expect(await visit('superadmin', url)).toBe(url);
  });
});

describe('routes of «Este móvil» (issue 0247)', () => {
  const paths = ['/this-device', '/this-device/link', '/this-device/unlink'];
  const shellState = { ...BROWSER_SHELL, native: true, configured: true, serverUrls: ['https://nas.local:8443'] };

  async function visit(shell: ShellState, url: string): Promise<string> {
    const user = signal<Me | null>({ id: 'u1', userName: 'u', displayName: 'U', role: 'user', principalType: 'user' });
    TestBed.configureTestingModule({
      providers: [
        provideRouter(appRoutes(shell)),
        { provide: AuthService, useValue: { user, ensureSession: async () => true, rememberReturnUrl: () => undefined } },
        { provide: SetupStatusService, useValue: { setupRequired: async () => false } },
      ],
    });
    const router = TestBed.inject(Router);
    await router.navigateByUrl(url);
    return router.url;
  }

  it.each(paths)('has %s in the app', async (url) => {
    expect(await visit(shellState, url)).toBe(url);
  });

  it.each(paths)('does not have %s in the browser', async (url) => {
    expect(await visit(BROWSER_SHELL, url)).toBe('/files');
  });
});
