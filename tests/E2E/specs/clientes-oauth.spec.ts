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

  refresh(clientId: string, refreshToken: string): Promise<Response> {
    return fetch(`${pwaUrl}/connect/token`, {
      method: 'POST',
      headers: { 'content-type': 'application/x-www-form-urlencoded' },
      body: new URLSearchParams({ grant_type: 'refresh_token', client_id: clientId, refresh_token: refreshToken }),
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
test.describe('Clientes OAuth y consentimiento', () => {
  let client: LoopbackClient;

  test.beforeEach(async () => {
    client = await LoopbackClient.start();
  });

  test.afterEach(async () => {
    await client.close();
  });

  test('alta de un cliente y aprobación sin Sesión previa de la PWA: se inicia, se elige una carpeta y el cliente recibe el código y lo canjea; después se edita y se revoca la conexión', async ({ page, browser }) => {
    test.slow();
    const name = `Asistente ${uniqueUserName('claude')}`;
    const clientId = await registerClient(page, name);
    await expect(page.getByTestId('oauth-client-row').filter({ hasText: clientId }).getByTestId('oauth-client-name')).toHaveText(name);
    await expectAccessible(page, 'clientes OAuth');
    const user = await createActiveUser('user', 'consent');

    const context = await browser.newContext();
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
      const tokens = (await token.json()) as { access_token: string; refresh_token: string };
      expect(tokens).toEqual({ ...tokens, access_token: expect.any(String), refresh_token: expect.any(String) });

      // The connection that the grant has just created (issue 0294).
      await guest.goto(`${pwaUrl}/account/connections`);
      const connection = guest.getByTestId('connection');
      await expect(connection).toHaveCount(1);
      await expect(connection.getByRole('heading', { level: 2 })).toHaveText(name);
      await expect(connection.getByText('Ver y descargar', { exact: true })).toBeVisible();
      await expect(connection.getByText('Crear y modificar', { exact: true })).toHaveCount(0);
      await expect(connection.getByText('Sesiones activas: 1', { exact: true })).toBeVisible();
      await expect(connection.getByText('Ya no existe', { exact: true })).toHaveCount(0);
      await expectAccessible(guest, 'conexiones de IA');

      const approvalNotice = 'Las acciones destructivas exigen tu aprobación en Device Cloud.';
      const editor = (tab: Page) => tab.getByRole('dialog');
      const openEditor = async (tab: Page) => {
        await tab.getByTestId('connection-edit').click();
        await expect(editor(tab).getByTestId('scope-folder')).toHaveCount(1);
        await expect(editor(tab).getByTestId('connection-save')).toBeEnabled();
      };
      const write = (tab: Page) => editor(tab).getByRole('checkbox', { name: 'Crear y modificar', exact: true });
      const approval = (tab: Page) => editor(tab).getByTestId('scope-require-approval');

      // A second tab keeps the editor open with the version that the first one is about to replace.
      const other = await context.newPage();
      await other.goto(`${pwaUrl}/account/connections`);
      await openEditor(other);

      await openEditor(guest);
      await expectAccessible(guest, 'editar una conexión');
      const move = (tab: Page) => editor(tab).getByRole('checkbox', { name: 'Mover y renombrar', exact: true });
      await write(guest).check();
      await move(guest).check();
      await approval(guest).check();
      await editor(guest).getByTestId('connection-save').click();
      await expect(guest.getByText('Cambios guardados', { exact: true })).toBeVisible();
      await guest.reload();
      await expect(connection.getByText('Crear y modificar', { exact: true })).toBeVisible();
      await expect(connection.getByText(approvalNotice, { exact: true })).toBeVisible();
      await openEditor(guest);
      await expect(write(guest)).toBeChecked();
      await expect(approval(guest)).toBeChecked();
      await editor(guest).getByRole('button', { name: 'Cancelar', exact: true }).click();

      // The other tab gets the warning, keeps what was chosen and saves over the version it has just read.
      await write(other).check();
      await editor(other).getByTestId('connection-save').click();
      await expect(editor(other).getByTestId('connection-error')).toContainText('Otra persona cambió esta conexión; revisa los datos');
      await expect(write(other)).toBeChecked();
      await expect(approval(other)).not.toBeChecked();
      const granted = editor(other).getByTestId('connection-current-grant');
      await expect(granted.getByRole('heading', { name: 'Concesión vigente', exact: true })).toBeVisible();
      await expect(granted.getByTestId('current-grant-action')).toHaveText([
        'Ver y descargar',
        'Crear y modificar',
        /Mover y renombrar\s+Se quitará/,
      ]);
      await expect(granted.getByTestId('current-grant-approval')).toHaveText(approvalNotice);
      await expectAccessible(other, 'editar una conexión tras un conflicto');
      await editor(other).getByTestId('connection-save').click();
      await expect(other.getByText('Cambios guardados', { exact: true })).toBeVisible();
      await expect(other.getByTestId('connection').getByText(approvalNotice, { exact: true })).toHaveCount(0);
      await guest.reload();
      await expect(connection.getByText('Crear y modificar', { exact: true })).toBeVisible();
      await expect(connection.getByText(approvalNotice, { exact: true })).toHaveCount(0);

      // Closing the editor after another conflict leaves the list as the server has it now.
      await openEditor(other);
      await openEditor(guest);
      await approval(guest).check();
      await editor(guest).getByTestId('connection-save').click();
      await expect(guest.getByText('Cambios guardados', { exact: true })).toBeVisible();
      await move(other).check();
      await editor(other).getByTestId('connection-save').click();
      await expect(editor(other).getByTestId('connection-current-grant')).toBeVisible();
      await other.keyboard.press('Escape');
      await expect(editor(other)).toHaveCount(0);
      await expect(other.getByTestId('connection').getByText(approvalNotice, { exact: true })).toBeVisible();
      await other.close();

      await guest.goto(`${pwaUrl}/approvals`);
      await expect(guest.getByText('No hay solicitudes')).toBeVisible();
      await expectAccessible(guest, 'bandeja de aprobaciones');

      // The client can renew its token until the connection is revoked, and no longer afterwards.
      const renewed = await client.refresh(clientId, tokens.refresh_token);
      expect(renewed.status).toBe(200);
      const { refresh_token: latest } = (await renewed.json()) as { refresh_token: string };
      await guest.goto(`${pwaUrl}/account/connections`);
      await guest.getByTestId('connection-revoke').click();
      await guest.getByRole('alertdialog').getByRole('button', { name: 'Revocar', exact: true }).click();
      await expect(guest.getByText('Conexión revocada', { exact: true })).toBeVisible();
      await expect(connection).toHaveCount(0);
      await guest.reload();
      await expect(guest.getByText('No has dado acceso a ninguna aplicación de IA.', { exact: true })).toBeVisible();
      const refused = await client.refresh(clientId, latest);
      expect(refused.status).toBe(400);
      expect(await refused.json()).toEqual(expect.objectContaining({ error: 'invalid_grant' }));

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

  // Issue 0309.
  test('alta de un cliente confidencial: el secreto se ve una sola vez y no admite loopback', async ({ page }) => {
    const name = `claude.ai ${uniqueUserName('web')}`;
    const callback = 'https://claude.ai/api/mcp/auth_callback';
    const loopback = /no admite 127\.0\.0\.1, \[::1\] ni localhost/;
    await login(page, superadmin.userName, superadmin.password);
    await page.goto('/admin/oauth-clients');
    await expect(page.getByRole('radio', { name: /^Público \(/ })).toBeChecked();
    await page.getByRole('radio', { name: /^Confidencial \(/ }).check();
    await page.getByLabel('Nombre visible').fill(name);
    const uris = page.getByLabel('Direcciones de retorno');
    await uris.fill('http://127.0.0.1/callback');
    await expect(uris).toHaveAttribute('aria-invalid', 'true');
    await expect(uris).toHaveAccessibleDescription(loopback);
    await expectAccessible(page, 'cliente confidencial con loopback');
    await uris.fill(callback);
    await expect(uris).not.toHaveAttribute('aria-invalid');

    // A client for MCP: dc.mcp cannot go with dc.api, and nothing is unchecked on its own.
    const api = page.getByRole('checkbox', { name: 'Usar la API en su nombre (dc.api)', exact: true });
    const mcp = page.getByRole('checkbox', { name: 'Usar Device Cloud como herramienta de una IA (dc.mcp)', exact: true });
    await mcp.check();
    await expect(api).toBeChecked();
    await expect(mcp).toHaveAccessibleDescription(/no pueden ir juntos/);
    await expectAccessible(page, 'cliente con dc.api y dc.mcp');
    await api.uncheck();
    await expect(mcp).not.toHaveAttribute('aria-invalid');
    await page.getByRole('button', { name: 'Registrar el cliente' }).click();

    const panel = page.getByTestId('shown-once');
    await expect(panel).toContainText('No se volverá a mostrar. Si lo pierdes, rota el secreto');
    await expect(panel).toBeFocused();
    const clientId = await page.getByTestId('shown-once-clientId').inputValue();
    const secret = await page.getByTestId('shown-once-clientSecret').inputValue();
    expect(secret).toMatch(/^dc_cs_/);
    await expect(page.getByTestId('copy-clientId')).toBeVisible();
    await expect(page.getByTestId('copy-clientSecret')).toBeVisible();
    await expectAccessible(page, 'secreto de un cliente confidencial');

    // The secret on screen is the one the server accepts (identity.md section 15.9).
    const revoke = (clientSecret: string) =>
      fetch(`${pwaUrl}/connect/revoke`, {
        method: 'POST',
        headers: { 'content-type': 'application/x-www-form-urlencoded' },
        body: new URLSearchParams({ client_id: clientId, client_secret: clientSecret, token: 'unknown' }),
      });
    const rejected = await revoke(`${secret}x`);
    expect(rejected.status).toBe(401);
    expect(await rejected.json()).toEqual(expect.objectContaining({ error: 'invalid_client' }));
    expect((await revoke(secret)).status).toBe(200);

    // Leaving without having copied it asks first.
    await page.getByRole('link', { name: 'Volver a Administración', exact: true }).click();
    await page.getByRole('alertdialog').getByTestId('stay').click();
    await expect(page.getByTestId('shown-once-clientSecret')).toHaveValue(secret);

    await panel.getByTestId('close-secret').click();
    await expect(panel).toHaveCount(0);
    const row = page.getByTestId('oauth-client-row').filter({ hasText: clientId });
    await expect(row).toContainText('Confidencial');
    await expect(row.getByTestId('oauth-client-secret-date')).toBeVisible();
    const kept = await page.evaluate(
      (value) =>
        [document.documentElement.outerHTML, location.href, JSON.stringify(localStorage), JSON.stringify(sessionStorage)].some((s) => s.includes(value)) ||
        [...document.querySelectorAll<HTMLInputElement>('input, textarea')].some((i) => i.value.includes(value)),
      secret,
    );
    expect(kept).toBe(false);

    await row.getByRole('button', { name: 'Editar' }).click();
    await expect(row.getByRole('checkbox', { name: /\(dc\.mcp\)$/ })).toBeChecked();
    await expect(row.getByRole('checkbox', { name: /\(dc\.api\)$/ })).not.toBeChecked();
    const editUris = row.getByLabel('Direcciones de retorno');
    await editUris.fill(`${callback}\nhttp://localhost:8080/cb`);
    await row.getByRole('button', { name: 'Guardar los cambios' }).click();
    await expect(editUris).toHaveAccessibleDescription(loopback);
    await expectAccessible(page, 'editar un cliente confidencial con loopback');
    await page.reload();
    await expect(row).toContainText(callback);
    await expect(row).not.toContainText('localhost:8080');

    // Rotation (issue 0310): the previous secret stops working, the new one is shown once.
    await row.getByRole('button', { name: 'Rotar secreto', exact: true }).click();
    const question = page.getByRole('dialog').or(page.getByRole('alertdialog'));
    await expect(question).toContainText('El secreto anterior deja de valer al momento');
    await expect(question).toContainText('se cierran todas las conexiones del cliente');
    await expectAccessible(page, 'confirmar la rotación del secreto');
    await question.getByRole('button', { name: 'Rotar secreto', exact: true }).click();
    await expect(panel).toBeFocused();
    await expect(page.getByTestId('shown-once-clientId')).toHaveValue(clientId);
    const next = await page.getByTestId('shown-once-clientSecret').inputValue();
    expect(next).toMatch(/^dc_cs_/);
    expect(next).not.toBe(secret);
    await expectAccessible(page, 'secreto rotado');
    expect((await revoke(secret)).status).toBe(401);
    expect((await revoke(next)).status).toBe(200);
    await panel.getByTestId('close-secret').click();
    await expect(panel).toHaveCount(0);
    await expect(row.getByTestId('oauth-client-secret-date')).toBeVisible();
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
