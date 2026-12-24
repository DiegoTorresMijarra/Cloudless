import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Page } from '@playwright/test';
import { assignUserToAdmin } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { pwaUrl } from '../support/config';
import { test, expect } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { createJob, jobBody, setUp } from '../support/jobs';
import { login } from '../support/pages';

// Issue 0210: the install page of the agent and the «Agente» section of a Device. The server serves the test catalog
// of agent-packages/ and a made-up public key (docker-compose.e2e.yml).
const KEY = 'RWQtestOnlytestOnlytestOnlytestOnlytestOnlytestOnlyNotAK';
const MSI = 'devicecloud-agent-pc-1.5.0-win-x64.msi';
const REJECTED = 'Este agente usa un protocolo que el servidor ya no admite: actualízalo';

const cards = (page: Page) => page.getByTestId('package-card');
const agentSection = (page: Page) => page.getByTestId('agent-section');

/** A request of the Device with the headers of the agent (protocolo-backup.md 8.2). */
async function contact(token: string, protocol = '1', version = '1.4.2'): Promise<number> {
  const response = await fetch(`${pwaUrl}/api/backup/device/jobs`, {
    headers: { authorization: `Bearer ${token}`, 'devicecloud-protocol': protocol, 'devicecloud-agent': `devicecloud-agent-pc/${version} (windows; x64)` },
  });
  return response.status;
}

async function axe(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

async function openInstall(page: Page, userName: string): Promise<void> {
  await login(page, userName, userPassword);
  await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Dispositivos' }).click();
  await page.getByRole('link', { name: 'Instalar el agente', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Instalar el agente');
}

test.describe('Instalar el agente', () => {
  test('descarga el paquete y la firma con la sesión y da la orden de verificación @mobile', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-lucia');
    await openInstall(page, user.userName);
    await expect(cards(page)).toHaveCount(3);
    const windows = cards(page).filter({ hasText: 'Windows (MSI)' });
    await expect(windows).toContainText(`minisign -Vm ${MSI} -P ${KEY}`);
    await expect(page.getByTestId('signing-key')).toContainText(KEY);

    const download = page.waitForEvent('download');
    await windows.getByRole('button', { name: 'Descargar el paquete de Windows (MSI)', exact: true }).click();
    const saved = await download;
    expect(saved.suggestedFilename()).toBe(MSI);
    expect(readFileSync(await saved.path(), 'utf8')).toBe(readFileSync(join(__dirname, '..', 'agent-packages', MSI), 'utf8'));

    const signature = page.waitForEvent('download');
    await windows.getByRole('button', { name: 'Descargar la firma (.minisig) de Windows (MSI)', exact: true }).click();
    expect((await signature).suggestedFilename()).toBe(`${MSI}.minisig`);

    // Only the session of the PWA is persisted (pwa.md 2.4): nothing of the download.
    expect(await page.evaluate(async () => [Object.keys(localStorage), (await indexedDB.databases()).map((d) => d.name).filter((n) => n?.includes('agent'))])).toEqual([['dc.auth.dc'], []]);
    await axe(page, 'install');

    await page.getByRole('button', { name: 'Generar código', exact: true }).click();
    await expect(page.getByTestId('link-code')).not.toBeEmpty();
    await expect(page.getByTestId('link-server-url')).toHaveText(new URL(pwaUrl).origin);
  });

  test.describe('sin paquetes', () => {
    // page.route does not see the requests that the service worker forwards: it is blocked here.
    test.use({ serviceWorkers: 'block' });

    test('con el catálogo vacío dice que el servidor no tiene paquetes', async ({ page }) => {
      await page.route('**/api/agent-releases', (route) =>
        route.fulfill({ json: { version: null, publishedAt: null, protocol: null, packages: [], signingPublicKey: null } }),
      );
      const user = await createActiveUser('user', 'e2e-lucia');
      await openInstall(page, user.userName);
      await expect(page.getByText('Este servidor no tiene paquetes del agente')).toBeVisible();
      await expect(cards(page)).toHaveCount(0);
      await axe(page, 'install empty');
    });
  });

  test('el Dispositivo muestra la versión del agente, la versión nueva y el protocolo rechazado', async ({ page }) => {
    const owner = await setUp();
    await createJob(owner.bearer, jobBody(owner.deviceId, owner.targetId));
    expect(await contact(owner.deviceToken)).toBe(200);
    await login(page, owner.user.userName, userPassword);
    await page.goto(`/devices/${owner.deviceId}/jobs`);
    await expect(agentSection(page)).toContainText('1.4.2');
    await expect(agentSection(page)).toContainText('Windows (x64)');
    await expect(agentSection(page)).not.toContainText(REJECTED);
    await expect(agentSection(page).getByRole('link', { name: 'Hay una versión nueva (1.5.0)', exact: true })).toHaveAttribute('href', '/devices/install');

    expect(await contact(owner.deviceToken, '99')).toBe(426);
    await page.reload();
    await expect(agentSection(page)).toContainText(REJECTED);
    await axe(page, 'agent section');
  });

  test('el admin gestor ve el agente en solo lectura, sin generar códigos', async ({ page }) => {
    const owner = await setUp();
    expect(await contact(owner.deviceToken)).toBe(200);
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const ana = await createActiveUser('admin', 'e2e-ana');
    await assignUserToAdmin(root, ana.id, owner.user.id);
    await login(page, ana.userName, userPassword);
    await page.goto(`/devices/${owner.deviceId}/jobs?userId=${owner.user.id}`);
    await expect(agentSection(page)).toContainText('1.4.2');
    await expect(page.getByRole('button', { name: 'Generar código' })).toHaveCount(0);
    await axe(page, 'agent section read only');
  });
});
