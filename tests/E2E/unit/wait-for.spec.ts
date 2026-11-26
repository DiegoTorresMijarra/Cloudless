import { test, expect } from '@playwright/test';
import { spawnSync } from 'node:child_process';
import { waitForServices } from '../support/wait-for';

const ok = async () => ({ ok: true, status: 200 });
const down = async () => {
  throw new Error('ECONNREFUSED');
};

test.describe('Espera de servicios de la suite', () => {
  test('termina cuando todos los servicios responden', async () => {
    await waitForServices(
      [
        { name: 'devicecloud-server', url: 'http://x/health' },
        { name: 'pwa', url: 'http://y/' },
      ],
      { timeoutMs: 1000, intervalMs: 10, fetchFn: ok },
    );
  });

  test('espera a un servicio que tarda en arrancar', async () => {
    let calls = 0;
    await waitForServices([{ name: 'devicecloud-server', url: 'http://x/health' }], {
      timeoutMs: 2000,
      intervalMs: 10,
      fetchFn: async () => ({ ok: ++calls > 3, status: calls > 3 ? 200 : 503 }),
    });
    expect(calls).toBeGreaterThan(3);
  });

  test('falla nombrando solo el servicio que no arrancó', async () => {
    const fetchFn = async (url: string) => (url.includes('health') ? down() : ok());
    const promise = waitForServices(
      [
        { name: 'devicecloud-server', url: 'http://x/health' },
        { name: 'pwa', url: 'http://y/' },
      ],
      { timeoutMs: 100, intervalMs: 10, fetchFn },
    );
    await expect(promise).rejects.toThrow(/devicecloud-server/);
    await expect(promise).rejects.not.toThrow(/\bpwa\b/);
  });

  test('un 503 cuenta como servicio no listo', async () => {
    await expect(
      waitForServices([{ name: 'devicecloud-server', url: 'http://x/health' }], {
        timeoutMs: 100,
        intervalMs: 10,
        fetchFn: async () => ({ ok: false, status: 503 }),
      }),
    ).rejects.toThrow(/devicecloud-server/);
  });
});

test.describe('Suite E2E sin stack', () => {
  test('la suite aborta de inmediato nombrando el servicio y sin ejecutar tests', () => {
    const result = spawnSync('npx', ['playwright', 'test'], {
      cwd: process.cwd(),
      encoding: 'utf8',
      env: {
        ...process.env,
        E2E_SERVER_URL: 'http://127.0.0.1:1',
        E2E_PWA_URL: 'http://127.0.0.1:2',
        E2E_READY_TIMEOUT_MS: '1500',
      },
    });
    const output = `${result.stdout}\n${result.stderr}`;
    expect(result.status).not.toBe(0);
    expect(output).toContain('devicecloud-server');
    expect(output).not.toMatch(/\d+ passed/);
    expect(output).not.toContain('Humo de la PWA');
  });
});
