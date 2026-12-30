import { createHash, randomBytes } from 'node:crypto';
import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import type { Page } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { pwaUrl } from '../support/config';
import { test, expect } from '../support/fixtures';
import { createActiveUser, superadmin, uniqueUserName, userPassword } from '../support/identity';
import { login, submitLogin } from '../support/pages';

/** A third-party application: it listens on loopback for the redirection and redeems the code with PKCE. */
class LoopbackClient {
  private readonly verifier = randomBytes(32).toString('base64url');
  private readonly state = randomBytes(8).toString('hex');

  private constructor(
    private readonly server: Server,
    readonly redirectUri: string,
  ) {}

  static async start(): Promise<LoopbackClient> {
    const server = createServer((_, response) => {
      response.writeHead(200, { 'content-type': 'text/html; charset=utf-8' });
      response.end('<!doctype html><title>Cliente de prueba</title><h1>Respuesta recibida</h1>');
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    return new LoopbackClient(server, `http://127.0.0.1:${(server.address() as AddressInfo).port}/callback`);
  }

  authorizeUrl(clientId: string): string {
    const query = new URLSearchParams({
      client_id: clientId,
      redirect_uri: this.redirectUri,
      response_type: 'code',
      scope: 'openid offline_access dc.api',
      code_challenge: createHash('sha256').update(this.verifier).digest('base64url'),
      code_challenge_method: 'S256',
      state: this.state,
    });
    return `${pwaUrl}/connect/authorize?${query}`;
  }

  /** The answer the browser delivered to the loopback address. */
  async answer(page: Page): Promise<URLSearchParams> {
    await expect(page.getByRole('heading', { name: 'Respuesta recibida' })).toBeVisible();
    const url = new URL(page.url());
    expect(`${url.origin}${url.pathname}`).toBe(this.redirectUri);
    expect(url.searchParams.get('state')).toBe(this.state);
    return url.searchParams;
  }

  redeem(clientId: string, code: string): Promise<Response> {
    return fetch(`${pwaUrl}/connect/token`, {
      method: 'POST',
      headers: { 'content-type': 'application/x-www-form-urlencoded' },
      body: new URLSearchParams({
        grant_type: 'authorization_code',
        client_id: clientId,
        code,
        redirect_uri: this.redirectUri,
        code_verifier: this.verifier,
      }),
    });
  }

  close(): Promise<void> {
    this.server.closeAllConnections();
    return new Promise((resolve) => this.server.close(() => resolve()));
  }
}

async function expectAccessible(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

/** The superadmin registers a client in the PWA; returns its client_id. The redirect URI has no port: loopback allows any. */
async function registerClient(page: Page, displayName: string): Promise<string> {
  await login(page, superadmin.userName, superadmin.password);
  await page.goto('/admin');
  await page.getByRole('main').getByRole('link', { name: 'Clientes OAuth', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Clientes OAuth');
  await page.getByLabel('Nombre visible').fill(displayName);
  await page.getByLabel('Direcciones de retorno').fill('http://127.0.0.1/callback');
  await page.getByRole('button', { name: 'Registrar el cliente' }).click();
  const created = page.getByTestId('oauth-client-created');
  await expect(created).toContainText('/.well-known/openid-configuration');
  await expect(page.getByTestId('oauth-client-id')).not.toBeEmpty();
  return (await page.getByTestId('oauth-client-id').innerText()).trim();
}

// Issues 0038 and 0293: OAuth client administration, the consent screen and the choice of scope.
/** An item of `GET /api/me/connections` for the client just authorized (identity.md 15.5). */
function connectionStub(clientId: string, displayName: string, redirectHost: string) {
  const id = '00000000-0000-4000-8000-000000000001';
  return {
    grantId: '00000000-0000-4000-8000-000000000002',
    client: { clientId, displayName, redirectHost },
    scopeNodeIds: [id],
    scopeActions: ['read'],
    requireOutOfBandApproval: false,
    nodes: [{ id, name: 'Documentos', path: 'Casa/Documentos' }],
    createdAt: '2026-01-01T10:00:00Z',
    updatedAt: '2026-01-01T10:00:00Z',
    activeSessions: 1,
    version: 1,
  };
}

test.describe('Clientes OAuth y consentimiento', () => {
  let client: LoopbackClient;

  test.beforeEach(async () => {
    client = await LoopbackClient.start();
  });

  test.afterEach(async () => {
    await client.close();
  });

  test('alta de un cliente y aprobación sin Sesión previa de la PWA: se inicia, se elige una carpeta y el cliente recibe el código y lo canjea', async ({ page, browser }) => {
    const name = `Asistente ${uniqueUserName('claude')}`;
    const clientId = await registerClient(page, name);
    await expect(page.getByTestId('oauth-client-row').filter({ hasText: clientId }).getByTestId('oauth-client-name')).toHaveText(name);
    await expectAccessible(page, 'clientes OAuth');
    const user = await createActiveUser('user', 'consent');

    // Playwright only routes requests the service worker does not make (the connections stub below).
    const context = await browser.newContext({ serviceWorkers: 'block' });
    try {
      const guest = await context.newPage();
      const consentRequests: Record<string, string>[] = [];
      guest.on('request', (request) => {
        if (new URL(request.url()).pathname.startsWith('/api/auth/consent')) consentRequests.push(request.headers());
      });

      await guest.goto(client.authorizeUrl(clientId));
      await submitLogin(guest, user.userName, userPassword);
      await expect(guest.getByRole('heading', { level: 1 })).toHaveText('Autorizar una aplicación');
      await expect(guest.getByTestId('consent-client-name')).toHaveText(name);
      await expect(guest.getByTestId('consent-client-id')).toHaveText(clientId);
      await expect(guest.getByTestId('consent-redirect-host')).toHaveText(new URL(client.redirectUri).host);
      await expect(guest.getByTestId('consent-scope')).toHaveText([
        'Identificarte en Device Cloud',
        'Seguir conectada cuando no la estés usando',
        'Usar Device Cloud en tu nombre, con tus permisos sobre Espacios y carpetas',
      ]);
      await expect(guest.getByTestId('consent-subject')).toContainText(`Vas a dar acceso a la cuenta de ${user.userName}`);
      await expect(guest.getByRole('button', { name: 'Aprobar' })).toBeDisabled();

      // The Session of the PWA was started on the way, without asking for the password again.
      await guest.getByTestId('scope-add-folder').click();
      await guest.getByTestId('picker-folder').first().click();
      await guest.getByTestId('picker-confirm').click();
      await expect(guest.getByTestId('scope-folder')).toHaveCount(1);
      await guest.getByRole('checkbox', { name: 'Ver y descargar', exact: true }).check();
      await expect(guest.getByRole('button', { name: 'Aprobar' })).not.toBeFocused();
      await expectAccessible(guest, 'consentimiento');

      await guest.getByRole('button', { name: 'Aprobar' }).click();
      const answer = await client.answer(guest);
      const code = answer.get('code');
      expect(code).toBeTruthy();
      const token = await client.redeem(clientId, code!);
      expect(token.status).toBe(200);
      expect(await token.json()).toEqual(expect.objectContaining({ access_token: expect.any(String) }));

      // Screens of E8 that the grant just given fills: connections, its editor and the approval inbox (issues 0294, 0292).
      // `GET /api/me/connections` (identity.md 15.5) is not on the server yet (it answers 404), so its answer is supplied
      // here to let axe see the list and the editor. This does NOT test the connections against the server.
      test.info().annotations.push({ type: 'stub', description: 'GET /api/me/connections: endpoint missing on the server' });
      await guest.route('**/api/me/connections', (route) => route.fulfill({ json: [connectionStub(clientId, name, new URL(client.redirectUri).host)] }));
      await guest.goto(`${pwaUrl}/account/connections`);
      await expect(guest.getByTestId('connection')).toHaveCount(1);
      await expectAccessible(guest, 'conexiones de IA');
      await guest.getByTestId('connection-edit').click();
      await expect(guest.getByRole('dialog').getByTestId('scope-folder')).toHaveCount(1);
      await expectAccessible(guest, 'editar una conexión');
      await guest.getByRole('dialog').getByRole('button', { name: 'Cancelar', exact: true }).click();
      await guest.goto(`${pwaUrl}/approvals`);
      await expect(guest.getByText('No hay solicitudes')).toBeVisible();
      await expectAccessible(guest, 'bandeja de aprobaciones');

      // The request is read and answered with the cookie of the login alone.
      expect(consentRequests.length).toBeGreaterThanOrEqual(2);
      for (const headers of consentRequests) expect(headers['authorization']).toBeUndefined();
    } finally {
      await context.close();
    }
  });

  test('un cliente sin `registeredBy` enseña la fecha de registro y se puede denegar', async ({ page, browser }) => {
    const clientId = await registerClient(page, `Asistente ${uniqueUserName('claude')}`);
    const user = await createActiveUser('user', 'noregistrar');

    const context = await browser.newContext({ serviceWorkers: 'block' });
    try {
      const guest = await context.newPage();
      // The server omits it for clients registered before E8 or whose registrar is gone, which cannot be arranged
      // through the API: the real answer is taken and the field removed.
      await guest.route('**/api/auth/consent/*', async (route) => {
        const response = await route.fetch();
        const body = await response.json();
        delete body.client.registeredBy;
        await route.fulfill({ response, json: body });
      });
      await guest.goto(client.authorizeUrl(clientId));
      await submitLogin(guest, user.userName, userPassword);
      await expect(guest.getByTestId('consent-client-id')).toHaveText(clientId);
      await expect(guest.getByTestId('consent-registered-by')).toHaveText(/^\s*Registrado el \S/);
      await expectAccessible(guest, 'consentimiento sin quien registró');

      await guest.getByRole('button', { name: 'Denegar' }).click();
      expect((await client.answer(guest)).get('error')).toBe('access_denied');
    } finally {
      await context.close();
    }
  });

  test('denegar con el service worker activo: el cliente recibe access_denied y nada se cachea', async ({ page, browser }) => {
    const clientId = await registerClient(page, `Asistente ${uniqueUserName('claude')}`);
    const user = await createActiveUser('user', 'deny');

    const context = await browser.newContext();
    try {
      const guest = await context.newPage();
      await login(guest, user.userName, userPassword);
      await guest.evaluate(() => navigator.serviceWorker.ready.then(() => true));
      await guest.reload();
      await expect.poll(() => guest.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true);

      await guest.goto(client.authorizeUrl(clientId));
      await expect(guest.getByTestId('consent-client-id')).toHaveText(clientId);
      expect(await guest.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true);
      const cached = await guest.evaluate(async () => {
        const paths: string[] = [];
        for (const name of await caches.keys())
          for (const request of await (await caches.open(name)).keys()) paths.push(new URL(request.url).pathname);
        return paths;
      });
      expect(cached).toContain('/index.html');
      expect(cached.filter((path) => path.startsWith('/api/') || path.startsWith('/connect/'))).toEqual([]);

      await guest.getByRole('button', { name: 'Denegar' }).click();
      const answer = await client.answer(guest);
      expect(answer.get('error')).toBe('access_denied');
      expect(answer.get('code')).toBeNull();
    } finally {
      await context.close();
    }
  });

  test('dirección de retorno rechazada, edición y desactivación contra el servidor', async ({ page }) => {
    const name = `Asistente ${uniqueUserName('editar')}`;
    const clientId = await registerClient(page, name);

    await page.getByLabel('Nombre visible').fill('Otro');
    await page.getByLabel('Direcciones de retorno').fill('http://example.org/callback');
    await page.getByRole('button', { name: 'Registrar el cliente' }).click();
    await expect(page.getByLabel('Direcciones de retorno')).toHaveAttribute('aria-invalid', 'true');
    await expect(page.getByLabel('Direcciones de retorno')).toHaveAccessibleDescription(/Alguna dirección de retorno no es válida/);
    await expectAccessible(page, 'clientes OAuth con error');

    const row = page.getByTestId('oauth-client-row').filter({ hasText: clientId });
    await row.getByRole('button', { name: 'Editar' }).click();
    await row.getByLabel('Nombre visible').fill(`${name} renombrado`);
    await row.getByRole('button', { name: 'Guardar los cambios' }).click();
    await expect(row.getByTestId('oauth-client-name')).toHaveText(`${name} renombrado`);
    await expect(row.getByRole('button', { name: 'Guardar los cambios' })).toHaveCount(0);

    await row.getByRole('button', { name: 'Desactivar' }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Desactivar' }).click();
    await expect(row).toContainText('Desactivado');
    await expect(row.getByRole('button')).toHaveCount(0);
  });

  test('un admin no ve la sección de clientes OAuth ni entra por la URL', async ({ page }) => {
    const admin = await createActiveUser('admin', 'sinclientes');
    await login(page, admin.userName, userPassword);
    await page.goto('/admin');
    await expect(page.getByRole('main').getByRole('link', { name: 'Usuarios', exact: true })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Clientes OAuth', exact: true })).toHaveCount(0);

    await page.goto('/admin/oauth-clients');
    await expect(page.locator('dc-notice').getByText('No tienes permiso para ver esta página')).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Clientes OAuth' })).toHaveCount(0);
  });
});
