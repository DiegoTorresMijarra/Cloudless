import { Injectable, inject } from '@angular/core';
import { AbstractSecurityStorage } from 'angular-auth-oidc-client';
import { SHELL, ShellState } from '../../shared/native/shell';
import { AuthTabChannel, AuthTabMessage, createBroadcastTabChannel } from './tab-channel';

/** Origin of a server address, to compare addresses; the address itself when it is not a URL. */
export function originOf(url: string): string {
  try {
    return new URL(url).origin;
  } catch {
    return url;
  }
}

/** `configId` of the only OIDC configuration of the PWA. */
export const AUTH_CONFIG_ID = 'dc';

export interface MemoryAccessToken {
  readonly value: string;
  /** Expiry in milliseconds since the epoch. */
  readonly expiresAt: number;
}

/** The server of the Android app: the one in use and every address the app is configured with (both are the same server). */
export interface ServerAddresses {
  readonly current: string;
  readonly configured: readonly string[];
}

/** What the refresh coordinator needs to know about the stored session. */
export interface RefreshState {
  accessToken(): MemoryAccessToken | null;
  refreshToken(): string | null;
  /** Resolves true as soon as another tab shares an access token different from `previous`, false after the timeout. */
  waitForAccessToken(previous: string | null, timeoutMs: number): Promise<boolean>;
  /** Asks the other tabs for their access token; true if a different, unexpired one arrives before the timeout. */
  requestTokenFromOtherTabs(timeoutMs: number): Promise<boolean>;
}

/** Keys of the library that live only in the memory of the tab (pwa.md section 4: the access token never persists). */
const MEMORY_KEYS = new Set(['authzData', 'access_token_expires_at', 'storageSilentRenewRunning']);

/** Keys of an authorization request in progress: per tab, so that two tabs can sign in at once. */
const TAB_KEYS = new Set([
  'codeVerifier',
  'authStateControl',
  'authNonce',
  'storageCodeFlowInProgress',
  'storageCustomParamsAuthRequest',
  'session_state',
]);

type Blob = Record<string, unknown>;

/** Successful answer of `/connect/token` (RFC 6749 section 5.1). */
export interface TokenResponse {
  readonly access_token: string;
  readonly expires_in: number;
  readonly refresh_token?: string;
  readonly id_token?: string;
  readonly token_type?: string;
  readonly scope?: string;
}

/**
 * Storage of angular-auth-oidc-client (pwa.md section 4). The library keeps one JSON object per configuration; this
 * class splits it:
 * - the access token (`authzData`, `authnResult.access_token`) and its expiry stay in memory;
 * - the PKCE request in progress stays in `sessionStorage` of the tab;
 * - the rest (refresh token, id token, discovery, user data) goes to `localStorage`, shared by every tab.
 * A new access token is handed to the other tabs over a `BroadcastChannel`, as is the sign out.
 */
@Injectable({
  providedIn: 'root',
  useFactory: () =>
    new DeviceCloudSecurityStorage(window.localStorage, window.sessionStorage, createBroadcastTabChannel(), serverOf(inject(SHELL))),
})
export class DeviceCloudSecurityStorage implements AbstractSecurityStorage, RefreshState {
  private memory = new Map<string, Blob>();
  private readonly tokenWaiters = new Set<() => void>();
  private readonly signOutListeners: (() => void)[] = [];

  constructor(
    private readonly local: Storage,
    private readonly session: Storage,
    private readonly channel: AuthTabChannel,
    private readonly server: ServerAddresses | null = null,
  ) {
    channel.subscribe((message) => this.onMessage(message));
    this.dropSessionOfAnotherServer();
  }

  read(key: string): string | null {
    const shared = parse(this.local.getItem(storageKey(key)));
    const tab = parse(this.session.getItem(storageKey(key)));
    const memory = this.memory.get(key);
    if (!shared && !tab && !memory) return null;
    const blob: Blob = { ...shared, ...tab };
    if (memory) {
      const { accessToken, ...rest } = memory;
      Object.assign(blob, rest);
      if (typeof accessToken === 'string' && isObject(blob['authnResult'])) {
        blob['authnResult'] = { ...blob['authnResult'], access_token: accessToken };
      }
    }
    return JSON.stringify(blob);
  }

  write(key: string, value: string): void {
    const blob = parse(value) ?? {};
    const shared: Blob = {};
    const tab: Blob = {};
    const memory: Blob = {};
    for (const [name, item] of Object.entries(blob)) {
      if (MEMORY_KEYS.has(name)) memory[name] = item;
      else if (TAB_KEYS.has(name)) tab[name] = item;
      else if (name === 'authnResult' && isObject(item)) {
        const { access_token, ...rest } = item;
        if (typeof access_token === 'string') memory['accessToken'] = access_token;
        shared[name] = rest;
      } else shared[name] = item;
    }
    const previous = this.accessTokenOf(key);
    this.store(this.local, key, shared);
    this.store(this.session, key, tab);
    if (this.server && key === AUTH_CONFIG_ID && this.refreshToken()) this.local.setItem(SERVER_KEY, this.server.current);
    if (Object.keys(memory).length > 0) this.memory.set(key, memory);
    else this.memory.delete(key);

    const token = this.accessTokenOf(key);
    // The library writes the token and then its expiry: both changes are announced.
    const changed = token !== null && (token.value !== previous?.value || token.expiresAt !== previous?.expiresAt);
    if (token && changed && key === AUTH_CONFIG_ID) {
      this.channel.post({ type: 'token', accessToken: token.value, expiresAt: token.expiresAt });
      this.notifyWaiters();
    }
  }

  remove(key: string): void {
    this.local.removeItem(storageKey(key));
    this.session.removeItem(storageKey(key));
    this.memory.delete(key);
    if (key === AUTH_CONFIG_ID) this.local.removeItem(SERVER_KEY);
  }

  clear(): void {
    this.remove(AUTH_CONFIG_ID);
  }

  /** The app keeps the server of the Session under another of its addresses. */
  moveTo(origin: string): void {
    if (this.refreshToken()) this.local.setItem(SERVER_KEY, origin);
  }

  /** Forgets the authorization request in progress (PKCE verifier, state, nonce), not the Session. */
  clearAuthorizationRequest(): void {
    this.session.removeItem(storageKey(AUTH_CONFIG_ID));
  }

  accessToken(): MemoryAccessToken | null {
    return this.accessTokenOf(AUTH_CONFIG_ID);
  }

  /**
   * Stores the answer of a refresh at the token endpoint in the same places as the library would: the access token
   * and its expiry in memory, the rotated refresh token and the id token in `localStorage`. Other tabs get the token.
   */
  storeTokenResponse(response: TokenResponse, now = Date.now()): void {
    const current = parse(this.read(AUTH_CONFIG_ID)) ?? {};
    const previous = isObject(current['authnResult']) ? current['authnResult'] : {};
    this.write(
      AUTH_CONFIG_ID,
      JSON.stringify({
        ...current,
        authnResult: { ...previous, ...response },
        authzData: response.access_token,
        access_token_expires_at: now + response.expires_in * 1000,
      }),
    );
  }

  refreshToken(): string | null {
    const result = parse(this.local.getItem(storageKey(AUTH_CONFIG_ID)))?.['authnResult'];
    return isObject(result) && typeof result['refresh_token'] === 'string' ? result['refresh_token'] : null;
  }

  waitForAccessToken(previous: string | null, timeoutMs: number): Promise<boolean> {
    const arrived = () => {
      const current = this.accessToken();
      return current !== null && current.value !== previous && current.expiresAt > Date.now();
    };
    if (arrived()) return Promise.resolve(true);
    return new Promise((resolve) => {
      const check = () => {
        if (!arrived()) return;
        done(true);
      };
      const timer = setTimeout(() => done(false), timeoutMs);
      const done = (result: boolean) => {
        clearTimeout(timer);
        this.tokenWaiters.delete(check);
        resolve(result);
      };
      this.tokenWaiters.add(check);
    });
  }

  /** Asks the other tabs for their access token; true if one arrives before the timeout. */
  requestTokenFromOtherTabs(timeoutMs: number): Promise<boolean> {
    const waiting = this.waitForAccessToken(this.accessToken()?.value ?? null, timeoutMs);
    this.channel.post({ type: 'token-request' });
    return waiting;
  }

  /** Tells the other tabs that the Session is over; they drop their access token. */
  announceSignOut(): void {
    this.channel.post({ type: 'signed-out' });
  }

  onSignedOut(listener: () => void): void {
    this.signOutListeners.push(listener);
  }

  private onMessage(message: AuthTabMessage): void {
    switch (message.type) {
      case 'token':
        this.adopt(message.accessToken, message.expiresAt);
        break;
      case 'token-request': {
        const token = this.accessToken();
        if (token && token.expiresAt > Date.now()) {
          this.channel.post({ type: 'token', accessToken: token.value, expiresAt: token.expiresAt });
        }
        break;
      }
      case 'signed-out':
        this.memory.delete(AUTH_CONFIG_ID);
        this.session.removeItem(storageKey(AUTH_CONFIG_ID));
        for (const listener of this.signOutListeners) listener();
        break;
    }
  }

  /**
   * In the app, a refresh token is only for the server that issued it: a Session of a server that is not configured
   * any more (or stored without saying which) is forgotten here, before anything can be sent.
   */
  private dropSessionOfAnotherServer(): void {
    if (!this.server || !this.refreshToken()) return;
    const stored = this.local.getItem(SERVER_KEY);
    if (!stored || !this.server.configured.includes(stored)) this.remove(AUTH_CONFIG_ID);
  }

  private adopt(accessToken: string, expiresAt: number): void {
    if (expiresAt <= Date.now()) return;
    const current = this.accessToken();
    if (current && current.expiresAt >= expiresAt) return;
    this.memory.set(AUTH_CONFIG_ID, {
      ...this.memory.get(AUTH_CONFIG_ID),
      authzData: accessToken,
      access_token_expires_at: expiresAt,
      accessToken,
    });
    this.notifyWaiters();
  }

  private accessTokenOf(key: string): MemoryAccessToken | null {
    const memory = this.memory.get(key);
    const value = memory?.['authzData'];
    const expiresAt = memory?.['access_token_expires_at'];
    if (typeof value !== 'string' || value === '') return null;
    return { value, expiresAt: typeof expiresAt === 'number' ? expiresAt : Number(expiresAt) || 0 };
  }

  private notifyWaiters(): void {
    for (const waiter of [...this.tokenWaiters]) waiter();
  }

  private store(storage: Storage, key: string, blob: Blob): void {
    if (Object.keys(blob).length === 0) storage.removeItem(storageKey(key));
    else storage.setItem(storageKey(key), JSON.stringify(blob));
  }
}

/** Origin of the server that issued the stored Session (only in the app: a browser already stores per origin). */
const SERVER_KEY = 'dc.auth.server';

/** The server of the app, or null in the browser. */
function serverOf(shell: ShellState): ServerAddresses | null {
  if (!shell.native || !shell.apiBaseUrl) return null;
  return { current: originOf(shell.apiBaseUrl), configured: shell.serverUrls.map(originOf) };
}

function storageKey(configId: string): string {
  return `dc.auth.${configId}`;
}

function parse(value: string | null): Blob | null {
  if (!value) return null;
  try {
    const parsed: unknown = JSON.parse(value);
    return isObject(parsed) ? parsed : null;
  } catch {
    return null;
  }
}

function isObject(value: unknown): value is Blob {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}
