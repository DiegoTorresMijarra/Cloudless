import { BROWSER_SHELL } from '../../shared/native/shell';
import { oidcConfiguration } from './auth-config';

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
    expect(config.redirectUrl).toBe('https://localhost/auth/callback');
    expect(config.postLogoutRedirectUri).toBe('https://localhost/login');
  });

  it('in the browser stays on the origin of the page', () => {
    expect(oidcConfiguration('https://cloud.example', BROWSER_SHELL).authWellknownEndpoints?.tokenEndpoint).toBe('https://cloud.example/connect/token');
  });
});
