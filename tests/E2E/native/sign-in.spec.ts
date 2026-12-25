import { expect } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { APP, SERVER, config, launch, skipWithoutBundle, test } from './fake-shell';

skipWithoutBundle();

const loginButton = { name: 'Iniciar sesión', exact: true } as const;
const logoutButton = { name: 'Cerrar sesión', exact: true } as const;
const NAS = { config: config([SERVER]) };

for (const colorScheme of ['light', 'dark'] as const) {
  test.describe(`inicio de sesión de la app, tema ${colorScheme} (issue 0245)`, () => {
    test.use({ colorScheme });

    test('entra con la pantalla aislada, sin contraseña en la PWA ni código en la URL', async ({ page }) => {
      const console: string[] = [];
      page.on('console', (message) => console.push(message.text()));
      const { calls, requests, server } = await launch(page, NAS);
      await page.goto(`${APP}/login`);
      await expect(page.getByRole('button', loginButton)).toBeVisible();
      await expect(page.getByRole('textbox')).toHaveCount(0);
      await expectNoA11yViolations(page, 'entrada de la app');

      await page.getByRole('button', loginButton).click();
      await expect(page.getByRole('button', logoutButton)).toBeVisible();
      await expect(page).toHaveURL(`${APP}/files`);

      const authorize = new URL((calls.find((c) => c.method === 'openAuthorization')!.options as { url: string }).url);
      expect(authorize.origin + authorize.pathname).toBe(`${SERVER}/connect/authorize`);
      expect(authorize.searchParams.get('client_id')).toBe('devicecloud-android');
      expect(authorize.searchParams.get('redirect_uri')).toBe('https://app.devicecloud.invalid/oauth/callback');
      expect(authorize.searchParams.get('code_challenge_method')).toBe('S256');
      expect(authorize.searchParams.get('state')).toBeTruthy();
      expect(authorize.searchParams.get('nonce')).toBeTruthy();
      expect(server.tokenRequests[0].get('client_id')).toBe('devicecloud-android');
      expect(server.tokenRequests[0].get('code')).toBe('code-1');
      expect(requests.filter((r) => new URL(r.url).pathname === '/api/auth/login')).toEqual([]);
      expect(console.filter((line) => line.includes('code-1') || line.includes(server.tokenRequests[0].get('code_verifier')!))).toEqual([]);
    });

    test('cancelar vuelve a la entrada sin error y permite reintentar', async ({ page }) => {
      const { server, calls } = await launch(page, NAS);
      server.screen = 'cancel';
      await page.goto(`${APP}/login`);
      await page.getByRole('button', loginButton).click();
      // The click returns before the screen opens: the attempt has ended when the app stops listening for its callback.
      await expect.poll(() => calls.filter((c) => c.method === 'removeListener').length).toBe(1);
      await expect(page.getByRole('button', loginButton)).toBeEnabled();
      await expect(page.getByRole('alert')).toHaveCount(0);
      expect(server.tokenRequests).toEqual([]);

      server.screen = 'approve';
      await page.getByRole('button', loginButton).click();
      await expect(page.getByRole('button', logoutButton)).toBeVisible();
    });

    test('una respuesta con otro state no se canjea', async ({ page }) => {
      const { server } = await launch(page, NAS);
      server.screen = 'wrong_state';
      await page.goto(`${APP}/login`);
      await page.getByRole('button', loginButton).click();
      await expect(page.getByRole('alert')).toContainText('No se pudo iniciar sesión. Vuelve a intentarlo');
      await expectNoA11yViolations(page, 'entrada con error');
      expect(server.tokenRequests).toEqual([]);
    });

    test('cerrar sesión revoca en el servidor, borra los tokens y entra otra persona', async ({ page }) => {
      const { server, requests } = await launch(page, NAS);
      await page.goto(`${APP}/login`);
      await page.getByRole('button', loginButton).click();
      await expect(page.getByTestId('user-display-name')).toHaveText('Ana Pérez');

      await page.getByRole('button', logoutButton).click();
      await expect(page.getByRole('button', loginButton)).toBeVisible();
      expect(requests.filter((r) => new URL(r.url).pathname === '/api/auth/logout')).toHaveLength(1);
      expect(await page.evaluate(() => localStorage.getItem('dc.auth.dc') ?? '')).not.toContain('refresh-');

      server.user = 'luis';
      await page.getByRole('button', loginButton).click();
      await expect(page.getByTestId('user-display-name')).toHaveText('Luis Gil');
    });
  });
}

test('si la app muere con la pantalla abierta, al volver se puede entrar de nuevo', async ({ page }) => {
  const { server, calls } = await launch(page, NAS);
  server.screen = 'hang';
  await page.goto(`${APP}/login`);
  await page.getByRole('button', loginButton).click();
  await expect.poll(() => calls.filter((c) => c.method === 'openAuthorization').length).toBe(1);
  await page.reload();

  server.screen = 'approve';
  await page.getByRole('button', loginButton).click();
  await expect(page.getByRole('button', logoutButton)).toBeVisible();
});

test('sin red, cerrar sesión borra la sesión del dispositivo', async ({ page, context }) => {
  const { server } = await launch(page, NAS);
  await page.goto(`${APP}/login`);
  await page.getByRole('button', loginButton).click();
  await expect(page.getByRole('button', logoutButton)).toBeVisible();

  server.offline = true;
  await context.setOffline(true);
  await page.getByRole('button', logoutButton).click();
  await expect(page.getByRole('button', loginButton)).toBeVisible();
  expect(await page.evaluate(() => localStorage.getItem('dc.auth.dc') ?? '')).not.toContain('refresh-');
});
