import { Injectable, InjectionToken, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { OidcSecurityService } from 'angular-auth-oidc-client';
import { IdentityApi, Me } from '../../shared/api/identity-api';
import { LockManagerLike } from './refresh-coordinator';
import { DeviceCloudSecurityStorage } from './security-storage';

/** Web Locks of the browser, or an in-tab mutex where they do not exist. */
export const AUTH_LOCKS = new InjectionToken<LockManagerLike>('AUTH_LOCKS', {
  providedIn: 'root',
  factory: () => ({ request: (_name, callback) => callback() }),
});

/** Waits of the cross-tab coordination, in milliseconds. */
export interface AuthTimings {
  /** How long a new tab waits for another tab to hand over its access token. */
  readonly tabAnswerMs: number;
  /** How long a tab waits for the access token of a tab that has just rotated the refresh token. */
  readonly otherTabRefreshMs: number;
}

export const AUTH_TIMINGS = new InjectionToken<AuthTimings>('AUTH_TIMINGS', {
  providedIn: 'root',
  factory: () => ({ tabAnswerMs: 150, otherTabRefreshMs: 2000 }),
});

/** Stub: implemented after its tests. */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly oidc = inject(OidcSecurityService);
  private readonly storage = inject(DeviceCloudSecurityStorage);
  private readonly api = inject(IdentityApi);
  private readonly router = inject(Router);
  private readonly locks = inject(AUTH_LOCKS);

  private readonly currentUser = signal<Me | null>(null);
  readonly user = this.currentUser.asReadonly();
  readonly isAdmin = computed(() => false);

  ensureSession(): Promise<boolean> {
    return Promise.resolve(false);
  }

  getValidAccessToken(): Promise<string | null> {
    return Promise.resolve(null);
  }

  refresh(): Promise<boolean> {
    return Promise.resolve(false);
  }

  rememberReturnUrl(_url: string): void {}

  beginAuthorize(): void {}

  completeCallback(): Promise<string | null> {
    return Promise.resolve(null);
  }

  logout(): Promise<void> {
    return Promise.resolve();
  }

  handleUnauthenticated(): void {}
}
