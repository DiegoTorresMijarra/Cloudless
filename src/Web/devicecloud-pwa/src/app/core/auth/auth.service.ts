import { Injectable, InjectionToken, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { OidcSecurityService } from 'angular-auth-oidc-client';
import { firstValueFrom } from 'rxjs';
import { IdentityApi, Me } from '../../shared/api/identity-api';
import { LockManagerLike, RefreshCoordinator, browserLocks } from './refresh-coordinator';
import { AUTH_CONFIG_ID, DeviceCloudSecurityStorage } from './security-storage';

/** Web Locks of the browser, or an in-tab mutex where they do not exist. */
export const AUTH_LOCKS = new InjectionToken<LockManagerLike>('AUTH_LOCKS', {
  providedIn: 'root',
  factory: browserLocks,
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

/** Seconds before expiry at which an access token is renewed before use. */
const EXPIRY_SKEW_MS = 30_000;
/** Route to come back to after the login; per tab. */
const RETURN_URL_KEY = 'dc.auth.returnUrl';

/**
 * Session of the PWA (pwa.md section 4): Authorization Code + PKCE with angular-auth-oidc-client, access token in
 * memory, refresh coordinated across tabs, the user from `GET /api/me`.
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly oidc = inject(OidcSecurityService);
  private readonly storage = inject(DeviceCloudSecurityStorage);
  private readonly api = inject(IdentityApi);
  private readonly router = inject(Router);
  private readonly timings = inject(AUTH_TIMINGS);
  private readonly coordinator = new RefreshCoordinator(
    this.storage,
    inject(AUTH_LOCKS),
    () => this.performRefresh(),
    this.timings.otherTabRefreshMs,
  );

  private readonly currentUser = signal<Me | null>(null);
  readonly user = this.currentUser.asReadonly();
  readonly isAdmin = computed(() => {
    const role = this.currentUser()?.role;
    return role === 'admin' || role === 'superadmin';
  });

  private restoring: Promise<boolean> | null = null;

  constructor() {
    this.storage.onSignedOut(() => {
      if (!this.currentUser()) return;
      this.forget();
      void this.router.navigateByUrl('/login', { replaceUrl: true });
    });
  }

  /** True if there is a usable Session (restoring it from another tab or the refresh token if needed). */
  ensureSession(): Promise<boolean> {
    if (this.currentUser()) return Promise.resolve(true);
    this.restoring ??= this.restore().finally(() => (this.restoring = null));
    return this.restoring;
  }

  /** The access token, renewed first if it has expired or is about to. */
  async getValidAccessToken(): Promise<string | null> {
    const token = this.storage.accessToken();
    if (token && token.expiresAt - EXPIRY_SKEW_MS > Date.now()) return token.value;
    if (!this.storage.refreshToken()) return null;
    if (!(await this.refresh())) return null;
    return this.storage.accessToken()?.value ?? null;
  }

  refresh(): Promise<boolean> {
    return this.coordinator.refresh();
  }

  /** Remembers a route of this origin to come back to after the login. */
  rememberReturnUrl(url: string): void {
    sessionStorage.setItem(RETURN_URL_KEY, url);
  }

  /** Starts Authorization Code + PKCE: leaves the SPA for `/connect/authorize`. */
  beginAuthorize(): void {
    this.oidc.authorize(AUTH_CONFIG_ID);
  }

  /** Redeems the code of `/auth/callback`. Returns the route to go to, or null if the sign in failed. */
  async completeCallback(): Promise<string | null> {
    try {
      const result = await firstValueFrom(this.oidc.checkAuth(undefined, AUTH_CONFIG_ID));
      if (!result.isAuthenticated || !(await this.loadUser())) return null;
    } catch {
      return null;
    }
    const target = sessionStorage.getItem(RETURN_URL_KEY);
    sessionStorage.removeItem(RETURN_URL_KEY);
    return isLocalRoute(target) ? target : '/';
  }

  /** Revokes the Session on the server, forgets every token in every tab and goes to /login. */
  async logout(): Promise<void> {
    try {
      await firstValueFrom(this.api.logout());
    } catch {
      // The tokens are forgotten anyway; the Session ends when its refresh token expires.
    }
    this.forget();
    this.storage.announceSignOut();
    sessionStorage.removeItem(RETURN_URL_KEY);
    await this.router.navigateByUrl('/login', { replaceUrl: true });
  }

  /** The Session ended on the server (pwa.md section 6): back to /login, keeping the route to come back to. */
  handleUnauthenticated(): void {
    if (!this.router.url.startsWith('/login')) this.rememberReturnUrl(this.router.url);
    this.forget();
    void this.router.navigateByUrl('/login', { replaceUrl: true });
  }

  private async restore(): Promise<boolean> {
    let token = this.storage.accessToken();
    if (!token && this.storage.refreshToken()) {
      await this.storage.requestTokenFromOtherTabs(this.timings.tabAnswerMs);
      token = this.storage.accessToken();
    }
    if (!token || token.expiresAt - EXPIRY_SKEW_MS <= Date.now()) {
      if (!this.storage.refreshToken() || !(await this.refresh())) return false;
    }
    return this.loadUser();
  }

  private async loadUser(): Promise<boolean> {
    try {
      this.currentUser.set(await firstValueFrom(this.api.me()));
      return true;
    } catch {
      return false;
    }
  }

  private async performRefresh(): Promise<boolean> {
    const result = await firstValueFrom(this.oidc.forceRefreshSession(undefined, AUTH_CONFIG_ID));
    return !!result?.isAuthenticated && this.storage.accessToken() !== null;
  }

  private forget(): void {
    this.currentUser.set(null);
    try {
      this.oidc.logoffLocal(AUTH_CONFIG_ID);
    } catch {
      // Nothing to reset in the library.
    }
    this.storage.clear();
  }
}

/** Only an absolute path of this origin; never `//host` or a URL. */
function isLocalRoute(url: string | null): url is string {
  return !!url && url.startsWith('/') && !url.startsWith('//') && !url.startsWith('/\\');
}
