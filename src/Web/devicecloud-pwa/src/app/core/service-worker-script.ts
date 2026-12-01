/** Name of the Trusted Types policy of the service worker registration (pwa.md section 12). */
export const SERVICE_WORKER_POLICY = 'devicecloud-sw';

/** Script of the Angular service worker, relative to `<base href="/">`. */
export const SERVICE_WORKER_SCRIPT = 'ngsw-worker.js';

/** The part of `window.trustedTypes` used here. */
export interface TrustedTypesFactoryLike {
  createPolicy(name: string, rules: { createScriptURL(input: string): string }): { createScriptURL(input: string): unknown };
}

/** Script URL for `provideServiceWorker`. Placeholder until the test is green. */
export function serviceWorkerScriptUrl(_trustedTypes: TrustedTypesFactoryLike | undefined = undefined): string {
  return '';
}
