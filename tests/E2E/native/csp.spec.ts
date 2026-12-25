import { expect } from '@playwright/test';
import { shellCsp, test } from './fake-shell';

// If ContentSecurityPolicy.kt changes, this fails: check that the app still works under the new policy.
test('las pruebas sirven la app con la CSP de la concha (app-android.md §3.2)', () => {
  expect(shellCsp(['https://nas.local:8443/', 'https://casa.example'])).toBe(
    [
      "default-src 'self'",
      "script-src 'self'",
      "style-src 'self' 'unsafe-inline'",
      "img-src 'self' blob: data: https://nas.local:8443 https://casa.example",
      "media-src 'self' https://nas.local:8443 https://casa.example",
      "connect-src 'self' https://nas.local:8443 https://casa.example",
      "font-src 'self'",
      "object-src 'none'",
      "frame-src 'none'",
      "base-uri 'self'",
      "form-action 'none'",
      "require-trusted-types-for 'script'",
      'trusted-types angular angular#bundler',
    ].join('; '),
  );
});
