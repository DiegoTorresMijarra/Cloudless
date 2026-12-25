import { Injectable, inject } from '@angular/core';
import { OidcSecurityService } from 'angular-auth-oidc-client';
import { firstValueFrom } from 'rxjs';
import { bridgeErrorCode } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { toApiError } from '../http/api-error';
import { UserMessage, describeBridgeError, describeError } from '../http/error-messages';
import { NATIVE_REDIRECT_URI } from './auth-config';
import { AuthService } from './auth.service';
import { AUTH_CONFIG_ID, DeviceCloudSecurityStorage } from './security-storage';

export type SignInResult =
  | { readonly outcome: 'signed_in'; readonly target: string }
  | { readonly outcome: 'cancelled' }
  | { readonly outcome: 'failed'; readonly message: UserMessage };

/**
 * Sign in of the Android app (app-android.md section 3.3, ADR-0034): the password is typed in the isolated screen of
 * the plugin, which answers with the redirect in the `authCallback` event. The event is only listened to while a sign
 * in is pending, and only the callback of that attempt is exchanged. The URL never reaches the router or a log.
 */
@Injectable({ providedIn: 'root' })
export class NativeSignIn {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly oidc = inject(OidcSecurityService);
  private readonly auth = inject(AuthService);
  private readonly storage = inject(DeviceCloudSecurityStorage);
  private pending = false;

  /** A second call while one is pending does nothing and answers `cancelled`. */
  async signIn(): Promise<SignInResult> {
    if (this.pending) return { outcome: 'cancelled' };
    this.pending = true;
    try {
      // A request left by an attempt that never ended would make the library reuse its state.
      this.storage.clearAuthorizationRequest();
      const result = await this.attempt();
      if (result.outcome !== 'signed_in') this.storage.clearAuthorizationRequest();
      return result;
    } finally {
      this.pending = false;
    }
  }

  private async attempt(): Promise<SignInResult> {
    let url: string | null;
    let issuer: string | undefined;
    try {
      issuer = (await firstValueFrom(this.oidc.preloadAuthWellKnownDocument(AUTH_CONFIG_ID))).issuer;
      url = await firstValueFrom(this.oidc.getAuthorizeUrl(undefined, AUTH_CONFIG_ID));
    } catch (failure) {
      return failed(describeError(toApiError(failure)));
    }
    const state = url ? new URL(url).searchParams.get('state') : null;
    if (!url || !state) return failed(genericFailure());

    let callback: string | null = null;
    try {
      const listener = await this.bridge.addListener('authCallback', (event) => {
        if (callback === null && answers(event.url, state, issuer)) callback = event.url;
      });
      try {
        await this.bridge.openAuthorization({ url });
      } finally {
        await listener.remove();
      }
    } catch (failure) {
      const code = bridgeErrorCode(failure);
      return code === 'cancelled_by_user' ? { outcome: 'cancelled' } : failed(bridgeFailure(code));
    }
    if (callback === null || !hasCode(callback)) return failed(genericFailure());
    const target = await this.auth.completeCallback(callback);
    return target === null ? failed(genericFailure()) : { outcome: 'signed_in', target };
  }
}

/** True if `url` is the redirect of this attempt: our redirect URI, its `state` and, when sent, its `iss` (RFC 9207). */
function answers(url: string, state: string, issuer: string | undefined): boolean {
  if (!URL.canParse(url)) return false;
  const callback = new URL(url);
  const iss = callback.searchParams.get('iss');
  return `${callback.origin}${callback.pathname}` === NATIVE_REDIRECT_URI && callback.searchParams.get('state') === state && (iss === null || iss === issuer);
}

/** An `error=` redirect carries no code. */
function hasCode(url: string): boolean {
  const query = new URL(url).searchParams;
  return !!query.get('code') && !query.has('error');
}

function failed(message: UserMessage): SignInResult {
  return { outcome: 'failed', message };
}

function genericFailure(): UserMessage {
  return { text: $localize`No se pudo iniciar sesión. Vuelve a intentarlo`, details: [] };
}

function bridgeFailure(code: string | null): UserMessage {
  if (code === 'not_configured' || code === 'bridge_unsupported') return { text: describeBridgeError(code), details: [] };
  if (code === 'invalid_server_url') {
    return { text: $localize`No se pudo abrir el inicio de sesión: la dirección del servidor no es válida`, details: [] };
  }
  return genericFailure();
}
