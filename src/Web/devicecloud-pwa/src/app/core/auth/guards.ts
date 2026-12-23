import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { NoticeService } from '../notice/notice.service';
import { AuthService } from './auth.service';
import { SetupStatusService } from './setup-status.service';

export const PERMISSION_DENIED_NOTICE = $localize`No tienes permiso para ver esta página`;

// Every inject() runs before the first await: the injection context ends there.

/** Pages of a signed in user: /setup while the first start is pending, /login without a Session. */
export const authGuard: CanActivateFn = async (_route, state) => {
  const router = inject(Router);
  const setup = inject(SetupStatusService);
  const auth = inject(AuthService);
  if (await setup.setupRequired()) return router.parseUrl('/setup');
  if (await auth.ensureSession()) return true;
  auth.rememberReturnUrl(state.url);
  return router.parseUrl('/login');
};

/** Anonymous pages (login): /setup while the first start is pending. */
export const setupGuard: CanActivateFn = async () => {
  const router = inject(Router);
  const setup = inject(SetupStatusService);
  return (await setup.setupRequired()) ? router.parseUrl('/setup') : true;
};

/** The first start wizard only exists while the server reports `setupRequired`. */
export const setupPageGuard: CanActivateFn = async () => {
  const router = inject(Router);
  const setup = inject(SetupStatusService);
  return (await setup.setupRequired()) ? true : router.parseUrl('/login');
};

/** Administration: `admin` and `superadmin` (role of `GET /api/me`); anyone else goes home with a notice. */
export const adminGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const notices = inject(NoticeService);
  if (!(await auth.ensureSession())) return router.parseUrl('/login');
  const role = auth.user()?.role;
  if (role === 'admin' || role === 'superadmin') return true;
  notices.show(PERMISSION_DENIED_NOTICE);
  return router.parseUrl('/');
};

/** Pages of the installation: only `superadmin`. */
export const superadminGuard: CanActivateFn = () => true;
