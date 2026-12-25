import { BROWSER_SHELL } from '../../shared/native/shell';
import { NATIVE_CLIENT_ID, NATIVE_REDIRECT_URI, PWA_CLIENT_ID, oidcConfiguration } from './auth-config';
import { LogLevel } from 'angular-auth-oidc-client';

describe('OIDC configuration in the Android app (issue 0244)', () => {
  it('has the endpoints on the configured server and the redirects on the page', () => {
    const config = oidcConfiguration('https://localhost', { ...BROWSER_SHELL, native: true, apiBaseUrl: 'https://nas.local:8443' });
    expect(config.authority).toBe('https://nas.local:8443');
    expect(config.authWellknownEndpointUrl).toBe('https://nas.local:8443/.well-known/openid-configuration');
    expect(config.authWellknownEndpoints).toMatchObject({
      authorizationEndpoint: 'https://nas.local:8443/connect/authorize',
      tokenEndpoint: 'https://nas.local:8443/connect/token',
      revocationEndpoint: 'https://nas.local:8443/connect/revoke',
      userInfoEndpoint: 'https://nas.local:8443/connect/userinfo',
      jwksUri: 'https://nas.local:8443/.well-known/jwks',
    });
    expect(config.redirectUrl).toBe(NATIVE_REDIRECT_URI);
    expect(config.postLogoutRedirectUri).toBe('https://localhost/login');
  });

  it('is the client of the app, silent in the logs (issue 0245)', () => {
    const config = oidcConfiguration('https://localhost', { ...BROWSER_SHELL, native: true, apiBaseUrl: 'https://nas.local:8443' });
    expect(NATIVE_REDIRECT_URI).toBe('https://app.devicecloud.invalid/oauth/callback');
    expect(config.clientId).toBe(NATIVE_CLIENT_ID);
    // The library logs callback URLs, with their code, at debug level.
    expect(config.logLevel).toBe(LogLevel.None);
  });

  it('keeps the client and the redirect of the browser', () => {
    const config = oidcConfiguration('https://cloud.example', BROWSER_SHELL);
    expect(config.clientId).toBe(PWA_CLIENT_ID);
    expect(config.redirectUrl).toBe('https://cloud.example/auth/callback');
  });

  it('in the browser stays on the origin of the page', () => {
    expect(oidcConfiguration('https://cloud.example', BROWSER_SHELL).authWellknownEndpoints?.tokenEndpoint).toBe('https://cloud.example/connect/token');
  });
});
