import { readyTimeoutMs, services } from './config';
import { waitForServices } from './wait-for';

// Aborts the whole run before any test when a service is not up (no tests are executed).
export default async function globalSetup(): Promise<void> {
  await waitForServices(services, { timeoutMs: readyTimeoutMs });
}
