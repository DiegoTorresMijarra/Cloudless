import { SHELL } from '../../shared/native/shell';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Injectable, InjectionToken, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { OidcSecurityService } from 'angular-auth-oidc-client';
import { firstValueFrom, timeout } from 'rxjs';
import { IdentityApi, Me } from '../../shared/api/identity-api';
import { LockManagerLike, RefreshCoordinator, browserLocks } from './refresh-coordinator';
import { oidcClientId } from './auth-config';
import { AUTH_CONFIG_ID, DeviceCloudSecurityStorage, TokenResponse } from './security-storage';

/** Web Locks of the browser, or an in-tab mutex where they do not exist. */
export const AUTH_LOCKS = new InjectionToken<LockManagerLike>('AUTH_LOCKS', {
  providedIn: 'root',
  factory: browserLocks,
});

/** Waits of the cross-tab coordination, in milliseconds. */
export interface AuthTimings {
  /** How long a tab waits for another tab to hand over its access token (new tab, or before redeeming). */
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
/** The library retries the code exchange for ever while there is no network. */
const EXCHANGE_TIMEOUT_MS = 30_000;
/** Route to come back to after the login; per tab. */
const RETURN_URL_KEY = 'dc.auth.returnUrl';

/**
 * Session of the PWA (pwa.md section 4): Authorization Code + PKCE with angular-auth-oidc-client, access token in
 * memory, refresh coordinated across tabs, the user from `GET /api/me`.
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly oidc = inject(OidcSecurityService);
  private readonly http = inject(HttpClient);
  private readonly shell = inject(SHELL);
  private readonly storage = inject(DeviceCloudSecurityStorage);
  private readonly api = inject(IdentityApi);
  private readonly router = inject(Router);
  private readonly personGone = new Set<() => void>();
  private readonly timings = inject(AUTH_TIMINGS);
  private readonly coordinator = new RefreshCoordinator(
    this.storage,
    inject(AUTH_LOCKS),
    () => this.performRefresh(),
    this.timings.otherTabRefreshMs,
    this.timings.tabAnswerMs,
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

  /**
   * Redeems the code of `/auth/callback` or, in the Android app, of the callback `url` of the sign-in screen.
   * Returns the route to go to, or null if the sign in failed.
   */
  async completeCallback(url?: string): Promise<string | null> {
    try {
      const exchange = this.oidc.checkAuth(url, AUTH_CONFIG_ID);
      const result = await firstValueFrom(url ? exchange.pipe(timeout(EXCHANGE_TIMEOUT_MS)) : exchange);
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
      this.setUser(await firstValueFrom(this.api.me()));
      return true;
    } catch {
      return false;
    }
  }

  /**
   * Redeems the refresh token at the token endpoint of this origin. Done here and not with `forceRefreshSession` of the
   * library: the library only hands out the refresh token while it holds an access token, and after a reload the access
   * token (memory only) is gone. Any error (400 `invalid_grant`, network) ends in false through the coordinator.
   */
  private async performRefresh(): Promise<boolean> {
    const refreshToken = this.storage.refreshToken();
    if (!refreshToken) return false;
    const body = new URLSearchParams({ grant_type: 'refresh_token', client_id: oidcClientId(this.shell), refresh_token: refreshToken });
    let headers = new HttpHeaders({ 'Content-Type': 'application/x-www-form-urlencoded' });
    // Past the service worker. The Android app has none, and the CORS of the server does not allow the header.
    if (!this.shell.native) headers = headers.set('ngsw-bypass', 'true');
    const response = await firstValueFrom(this.http.post<TokenResponse>('/connect/token', body.toString(), { headers }));
    if (typeof response?.access_token !== 'string' || typeof response.expires_in !== 'number') return false;
    this.storage.storeTokenResponse(response);
    return this.storage.accessToken() !== null;
  }

  /**
   * Calls `listener` when the Session ends or another person takes the tab, before anything navigates.
   * Returns how to stop listening.
   */
  onPersonGone(listener: () => void): () => void {
    this.personGone.add(listener);
    return () => this.personGone.delete(listener);
  }

  private setUser(user: Me | null): void {
    const previous = this.currentUser();
    this.currentUser.set(user);
    if (previous && previous.id !== user?.id) this.personGone.forEach((listener) => listener());
  }

  private forget(): void {
    this.setUser(null);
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
