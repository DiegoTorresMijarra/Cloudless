// Single place for the URLs and time limits of the stack under test.
// Defaults match deploy/docker-compose.yml (server) and docker-compose.e2e.yml (PWA served by nginx).
export const serverUrl = process.env.E2E_SERVER_URL ?? 'http://127.0.0.1:8080';
export const pwaUrl = process.env.E2E_PWA_URL ?? 'http://127.0.0.1:4200';
export const readyTimeoutMs = Number(process.env.E2E_READY_TIMEOUT_MS ?? 120_000);

export interface ServiceToWaitFor {
  /** Compose service name, used in the failure message. */
  name: string;
  url: string;
}

export const services: ServiceToWaitFor[] = [
  { name: 'devicecloud-server', url: `${serverUrl}/health` },
  { name: 'pwa', url: pwaUrl },
];
