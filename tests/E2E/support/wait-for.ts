import type { ServiceToWaitFor } from './config';

export interface WaitOptions {
  timeoutMs: number;
  intervalMs?: number;
  /** Injectable for unit tests. */
  fetchFn?: (url: string) => Promise<{ ok: boolean; status: number }>;
}

async function isUp(url: string, fetchFn: NonNullable<WaitOptions['fetchFn']>): Promise<boolean> {
  try {
    return (await fetchFn(url)).ok;
  } catch {
    return false;
  }
}

/**
 * Waits until every service answers 2xx within the time limit. Rejects naming the services that
 * did not start (scenario "el servidor no está listo").
 */
export async function waitForServices(services: ServiceToWaitFor[], options: WaitOptions): Promise<void> {
  const { timeoutMs, intervalMs = 1000 } = options;
  const fetchFn =
    options.fetchFn ?? ((url: string) => fetch(url, { signal: AbortSignal.timeout(3000) }));
  const deadline = Date.now() + timeoutMs;
  let pending = [...services];

  for (;;) {
    const states = await Promise.all(pending.map((s) => isUp(s.url, fetchFn)));
    pending = pending.filter((_, i) => !states[i]);
    if (pending.length === 0) return;
    if (Date.now() + intervalMs > deadline) break;
    await new Promise((resolve) => setTimeout(resolve, intervalMs));
  }

  const detail = pending.map((s) => `${s.name} (${s.url})`).join(', ');
  throw new Error(
    `E2E: the stack is not ready after ${timeoutMs} ms. Service(s) that did not start: ${detail}. ` +
      'Start it with "npm run stack:up" (see tests/E2E/README.md).',
  );
}
