import { Injectable } from '@angular/core';
import { AbstractSecurityStorage } from 'angular-auth-oidc-client';
import { AuthTabChannel, createBroadcastTabChannel } from './tab-channel';

/** `configId` of the only OIDC configuration of the PWA. */
export const AUTH_CONFIG_ID = 'dc';

export interface MemoryAccessToken {
  readonly value: string;
  /** Expiry in milliseconds since the epoch. */
  readonly expiresAt: number;
}

/** What the refresh coordinator needs to know about the stored session. */
export interface RefreshState {
  accessToken(): MemoryAccessToken | null;
  refreshToken(): string | null;
  /** Resolves true as soon as another tab shares an access token different from `previous`, false after the timeout. */
  waitForAccessToken(previous: string | null, timeoutMs: number): Promise<boolean>;
}

/**
 * Storage of angular-auth-oidc-client (pwa.md section 4). Stub: implemented after its tests.
 */
@Injectable({
  providedIn: 'root',
  useFactory: () => new DeviceCloudSecurityStorage(window.localStorage, window.sessionStorage, createBroadcastTabChannel()),
})
export class DeviceCloudSecurityStorage implements AbstractSecurityStorage, RefreshState {
  constructor(
    private readonly local: Storage,
    private readonly session: Storage,
    private readonly channel: AuthTabChannel,
  ) {}

  read(_key: string): string | null {
    return null;
  }

  write(_key: string, _value: string): void {}

  remove(_key: string): void {}

  clear(): void {}

  accessToken(): MemoryAccessToken | null {
    return null;
  }

  refreshToken(): string | null {
    return null;
  }

  waitForAccessToken(_previous: string | null, _timeoutMs: number): Promise<boolean> {
    return Promise.resolve(false);
  }

  requestTokenFromOtherTabs(_timeoutMs: number): Promise<boolean> {
    return Promise.resolve(false);
  }

  announceSignOut(): void {}

  onSignedOut(_listener: () => void): void {}
}
