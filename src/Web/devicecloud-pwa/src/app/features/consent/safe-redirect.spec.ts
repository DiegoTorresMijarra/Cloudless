import { isSameOriginPath } from './safe-redirect';

describe('isSameOriginPath', () => {
  it('accepts a relative path of the same origin', () => {
    expect(
      isSameOriginPath(
        '/connect/authorize?client_id=x&redirect_uri=http%3A%2F%2F127.0.0.1&dc_consent=y',
      ),
    ).toBe(true);
  });

  it.each([
    'https://evil.example/connect/authorize',
    '//evil.example',
    '/\\evil.example',
    '/\t/evil.example',
    '/\n/evil.example',
    ' /connect/authorize',
    'javascript:alert(1)',
    'connect/authorize',
    '',
    undefined,
    null,
    42,
  ])('rejects %j', (value) => expect(isSameOriginPath(value)).toBe(false));
});
