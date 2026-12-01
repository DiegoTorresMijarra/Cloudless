/** Name of the Trusted Types policy of the service worker registration (pwa.md section 12). */
export const SERVICE_WORKER_POLICY = 'devicecloud-sw';

/** Script of the Angular service worker, relative to `<base href="/">`. */
export const SERVICE_WORKER_SCRIPT = 'ngsw-worker.js';

/** The part of `window.trustedTypes` used here. */
export interface TrustedTypesFactoryLike {
  createPolicy(name: string, rules: { createScriptURL(input: string): string }): { createScriptURL(input: string): unknown };
}

function browserTrustedTypes(): TrustedTypesFactoryLike | undefined {
  return (globalThis as { trustedTypes?: TrustedTypesFactoryLike }).trustedTypes;
}

/** The only script URL the policy lets through: anything else is a programming error or an attack. */
function allowOnlyServiceWorker(input: string): string {
  if (input !== SERVICE_WORKER_SCRIPT) throw new TypeError(`${SERVICE_WORKER_POLICY} only allows ${SERVICE_WORKER_SCRIPT}`);
  return input;
}

/**
 * Script URL for `provideServiceWorker`. With `require-trusted-types-for 'script'`, `navigator.serviceWorker.register`
 * only accepts a `TrustedScriptURL`; `@angular/service-worker` passes the value it gets as is, so the PWA gives it one
 * created by its own policy (user decision, 2026-12-01). Call it once: a policy name can only be created once.
 */
export function serviceWorkerScriptUrl(trustedTypes: TrustedTypesFactoryLike | undefined = browserTrustedTypes()): string {
  if (!trustedTypes) return SERVICE_WORKER_SCRIPT;
  const policy = trustedTypes.createPolicy(SERVICE_WORKER_POLICY, { createScriptURL: allowOnlyServiceWorker });
  // A TrustedScriptURL: register() accepts it where Angular types a string.
  return policy.createScriptURL(SERVICE_WORKER_SCRIPT) as string;
}
