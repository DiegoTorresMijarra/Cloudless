import {
  SERVICE_WORKER_POLICY,
  SERVICE_WORKER_SCRIPT,
  TrustedTypesFactoryLike,
  serviceWorkerScriptUrl,
} from './service-worker-script';

/** Records the policies created, like `window.trustedTypes`; the result is wrapped to tell it from a plain string. */
class FakeTrustedTypes implements TrustedTypesFactoryLike {
  readonly policies = new Map<string, { createScriptURL(input: string): string }>();

  createPolicy(name: string, rules: { createScriptURL(input: string): string }) {
    if (this.policies.has(name)) throw new TypeError(`Policy ${name} already exists`);
    this.policies.set(name, rules);
    return { createScriptURL: (input: string) => ({ trusted: rules.createScriptURL(input) }) };
  }
}

describe('serviceWorkerScriptUrl (pwa.md section 12, Trusted Types)', () => {
  it('registers the service worker through the devicecloud-sw policy', () => {
    const trustedTypes = new FakeTrustedTypes();

    const url = serviceWorkerScriptUrl(trustedTypes);

    expect(SERVICE_WORKER_POLICY).toBe('devicecloud-sw');
    expect([...trustedTypes.policies.keys()]).toEqual(['devicecloud-sw']);
    expect(url).toEqual({ trusted: 'ngsw-worker.js' });
  });

  it('the policy only accepts the script of the Angular service worker', () => {
    const trustedTypes = new FakeTrustedTypes();
    serviceWorkerScriptUrl(trustedTypes);
    const rules = trustedTypes.policies.get('devicecloud-sw')!;

    expect(rules.createScriptURL(SERVICE_WORKER_SCRIPT)).toBe('ngsw-worker.js');
    for (const other of ['/ngsw-worker.js', 'https://evil.example/ngsw-worker.js', 'data:text/javascript,1', 'main.js', '']) {
      expect(() => rules.createScriptURL(other)).toThrow(TypeError);
    }
  });

  it('uses the plain script name in browsers without Trusted Types', () => {
    expect(serviceWorkerScriptUrl(undefined)).toBe('ngsw-worker.js');
  });
});
