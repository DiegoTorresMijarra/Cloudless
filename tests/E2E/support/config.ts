// Single place for the URLs and time limits of the stack under test.
// Defaults match deploy/docker-compose.yml: since issue 0035 the Host serves the PWA on the same origin as the API.
export const serverUrl = process.env.E2E_SERVER_URL ?? 'http://127.0.0.1:8080';
export const pwaUrl = process.env.E2E_PWA_URL ?? serverUrl;
export const readyTimeoutMs = Number(process.env.E2E_READY_TIMEOUT_MS ?? 120_000);

export interface ServiceToWaitFor {
  /** Compose service name, used in the failure message. */
  name: string;
  url: string;
}

export const services: ServiceToWaitFor[] = [
  { name: 'devicecloud-server', url: `${serverUrl}/health` },
  { name: 'devicecloud-server (PWA)', url: pwaUrl },
];
