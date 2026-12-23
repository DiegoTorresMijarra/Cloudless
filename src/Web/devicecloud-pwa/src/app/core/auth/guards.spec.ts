import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, Router, RouterStateSnapshot, UrlTree, provideRouter } from '@angular/router';
import { Me } from '../../shared/api/identity-api';
import { NoticeService } from '../notice/notice.service';
import { AuthService } from './auth.service';
import { PERMISSION_DENIED_NOTICE, adminGuard, authGuard, setupGuard, setupPageGuard, superadminGuard } from './guards';
import { SetupStatusService } from './setup-status.service';

describe('guards', () => {
  let setupRequired: boolean;
  let hasSession: boolean;
  let user: ReturnType<typeof signal<Me | null>>;
  let auth: { ensureSession: ReturnType<typeof vi.fn>; rememberReturnUrl: ReturnType<typeof vi.fn>; user: typeof user };

  beforeEach(() => {
    setupRequired = false;
    hasSession = false;
    user = signal<Me | null>(null);
    auth = { ensureSession: vi.fn(async () => hasSession), rememberReturnUrl: vi.fn(), user };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: AuthService, useValue: auth },
        { provide: SetupStatusService, useValue: { setupRequired: async () => setupRequired } },
      ],
    });
  });

  const run = (guard: typeof authGuard, url = '/account') =>
    TestBed.runInInjectionContext(() => guard({} as ActivatedRouteSnapshot, { url } as RouterStateSnapshot)) as Promise<boolean | UrlTree>;
  const path = (result: boolean | UrlTree) => (result instanceof UrlTree ? TestBed.inject(Router).serializeUrl(result) : result);

  describe('authGuard', () => {
    it('sends to /setup while the first start is pending', async () => {
      setupRequired = true;
      expect(path(await run(authGuard))).toBe('/setup');
    });

    it('sends to /login without a session and remembers where the user was going', async () => {
      expect(path(await run(authGuard, '/account'))).toBe('/login');
      expect(auth.rememberReturnUrl).toHaveBeenCalledWith('/account');
    });

    it('lets a signed in user through', async () => {
      hasSession = true;
      expect(await run(authGuard)).toBe(true);
    });
  });

  describe('setupGuard', () => {
    it('sends to /setup while the first start is pending', async () => {
      setupRequired = true;
      expect(path(await run(setupGuard, '/login'))).toBe('/setup');
    });

    it('lets through once the first start is done', async () => {
      expect(await run(setupGuard, '/login')).toBe(true);
    });
  });

  describe('setupPageGuard', () => {
    it('opens the wizard only while the first start is pending', async () => {
      setupRequired = true;
      expect(await run(setupPageGuard, '/setup')).toBe(true);
    });

    it('sends to /login once the first start is done', async () => {
      expect(path(await run(setupPageGuard, '/setup'))).toBe('/login');
    });
  });

  describe('adminGuard', () => {
    const me = (role: Me['role']): Me => ({ id: '1', userName: 'ana', displayName: 'Ana', role, principalType: 'user' });

    it('sends a user home with the permission notice', async () => {
      hasSession = true;
      user.set(me('user'));
      expect(path(await run(adminGuard, '/admin'))).toBe('/files');
      expect(TestBed.inject(NoticeService).message()).toBe(PERMISSION_DENIED_NOTICE);
    });

    it.each(['admin', 'superadmin'] as const)('lets an %s through', async (role) => {
      hasSession = true;
      user.set(me(role));
      expect(await run(adminGuard, '/admin')).toBe(true);
    });
  });

  describe('superadminGuard (issue 0153)', () => {
    const me = (role: Me['role']): Me => ({ id: 'u1', userName: 'u', displayName: 'U', role, principalType: 'user' });

    it.each(['user', 'admin'] as const)('sends a %s to /files with a notice', async (role) => {
      hasSession = true;
      user.set(me(role));
      expect(path(await run(superadminGuard, '/admin/settings'))).toBe('/files');
      expect(TestBed.inject(NoticeService).message()).toBe(PERMISSION_DENIED_NOTICE);
    });

    it('lets the superadmin through', async () => {
      hasSession = true;
      user.set(me('superadmin'));
      expect(await run(superadminGuard, '/admin/settings')).toBe(true);
    });
  });
});
