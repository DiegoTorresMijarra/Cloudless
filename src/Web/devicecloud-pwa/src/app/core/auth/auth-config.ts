import { EnvironmentProviders, Provider, isDevMode } from '@angular/core';
import { AbstractSecurityStorage, LogLevel, OpenIdConfiguration, provideAuth } from 'angular-auth-oidc-client';
import { BROWSER_SHELL, ShellState } from '../../shared/native/shell';
import { AUTH_CONFIG_ID, DeviceCloudSecurityStorage } from './security-storage';

/** First-party public client of the PWA (docs/modules/identity.md, `FirstPartyClients`). */
export const PWA_CLIENT_ID = 'devicecloud-pwa';
/** Public client of the Android app (app-android.md section 3.3). */
export const NATIVE_CLIENT_ID = 'devicecloud-android';
/** Never loaded: the isolated sign-in screen of the app captures it (ADR-0034). */
export const NATIVE_REDIRECT_URI = 'https://app.devicecloud.invalid/oauth/callback';

/**
 * OIDC configuration (pwa.md section 4). The authority is the origin that served the PWA; in the Android app, the
 * configured server. Every endpoint is fixed to it, whatever the discovery document says: the issuer is the first
 * PublicUrl and may be another host, but the CSP only allows that origin. The redirect URIs are pages of the PWA.
 */
export function oidcConfiguration(origin: string, shell: ShellState = BROWSER_SHELL): OpenIdConfiguration {
  const server = shell.apiBaseUrl || origin;
  return {
    configId: AUTH_CONFIG_ID,
    authority: server,
    authWellknownEndpointUrl: `${server}/.well-known/openid-configuration`,
    authWellknownEndpoints: {
      authorizationEndpoint: `${server}/connect/authorize`,
      tokenEndpoint: `${server}/connect/token`,
      revocationEndpoint: `${server}/connect/revoke`,
      userInfoEndpoint: `${server}/connect/userinfo`,
      jwksUri: `${server}/.well-known/jwks`,
    },
    strictIssuerValidationOnWellKnownRetrievalOff: true,
    redirectUrl: `${origin}/auth/callback`,
    postLogoutRedirectUri: `${origin}/login`,
    checkRedirectUrlWhenCheckingIfIsCallback: true,
    clientId: PWA_CLIENT_ID,
    scope: 'openid profile offline_access dc.api',
    responseType: 'code',
    useRefreshToken: true,
    // The refresh is driven by AuthService and the RefreshCoordinator (Web Locks), never by the library on its own.
    silentRenew: false,
    useRefreshTokenLock: false,
    triggerRefreshWhenIdTokenExpired: false,
    ignoreNonceAfterRefresh: true,
    renewTimeBeforeTokenExpiresInSeconds: 30,
    autoUserInfo: false,
    // AuthCallbackPage navigates to the remembered route itself.
    triggerAuthorizationResultEvent: true,
    postLoginRoute: '/',
    unauthorizedRoute: '/login',
    forbiddenRoute: '/',
    // The library adds `ngsw-bypass` to its requests so the service worker never answers them.
    ngswBypass: true,
    logLevel: isDevMode() ? LogLevel.Warn : LogLevel.None,
  };
}

export function provideDeviceCloudAuth(origin = window.location.origin, shell: ShellState = BROWSER_SHELL): (Provider | EnvironmentProviders)[] {
  return [
    provideAuth({ config: oidcConfiguration(origin, shell) }),
    // After provideAuth, so that it replaces the default sessionStorage.
    { provide: AbstractSecurityStorage, useExisting: DeviceCloudSecurityStorage },
  ];
}
