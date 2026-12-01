import { CanActivateFn } from '@angular/router';

/** Stubs: implemented after their tests. */
export const authGuard: CanActivateFn = () => true;
export const setupGuard: CanActivateFn = () => true;
export const setupPageGuard: CanActivateFn = () => true;
export const adminGuard: CanActivateFn = () => true;

export const PERMISSION_DENIED_NOTICE = 'No tienes permiso para ver esta página';
