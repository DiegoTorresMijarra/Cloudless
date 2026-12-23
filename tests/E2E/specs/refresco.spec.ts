import type { BrowserContext, Page, Request } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { createActiveUser, userPassword, type CreatedUser } from '../support/identity';
import { formFields, login } from '../support/pages';

// Issue 0035: refresh of the access token (rotating refresh token, RefreshReuseLeeway = 0, Web Locks between tabs).
// The access token lives 15 minutes (minimum 5): instead of waiting, the browser clock is moved past the expiry, so the
// PWA sees its token as expired, as it would after a real wait. The server-side rejection (401) is simulated in the
// last test, where the interceptor must refresh and repeat the request.
const pastTheExpiry = '16:00';

function isRefresh(request: Request): boolean {
  return (
    request.method() === 'POST' &&
    new URL(request.url()).pathname === '/connect/token' &&
    formFields(request.postData()).get('grant_type') === 'refresh_token'
  );
}

function countRefreshes(context: BrowserContext): { requests: Request[] } {
  const seen = { requests: [] as Request[] };
  context.on('request', (r) => {
    if (isRefresh(r)) seen.requests.push(r);
  });
  return seen;
}

async function openAccount(page: Page): Promise<void> {
  await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Cuenta' }).click();
}

async function openHome(page: Page): Promise<void> {
  await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Archivos' }).click();
}

async function expectAccountLoaded(page: Page, user: CreatedUser): Promise<void> {
  await expect(page).toHaveURL(/\/account$/);
  await expect(page.getByTestId('profile-username')).toHaveText(user.userName);
  await expect(page.getByTestId('session').first()).toBeVisible();
}

test.describe('Refresco del access token', () => {
  let user: CreatedUser;

  test.beforeAll(async () => {
    user = await createActiveUser('user', 'e2e-refresco');
  });

  test('con el token caducado la PWA lo refresca y hace la petición sin intervención', async ({ page, context }) => {
    await page.clock.install();
    await login(page, user.userName, userPassword);
    const refreshes = countRefreshes(context);

    await page.clock.fastForward(pastTheExpiry);
    await openAccount(page);

    await expectAccountLoaded(page, user);
    expect(refreshes.requests).toHaveLength(1);
    expect((await refreshes.requests[0].response())?.status()).toBe(200);
  });

  test('dos pestañas con el token caducado canjean el refresh token una sola vez', async ({ context }) => {
    const first = await context.newPage();
    const second = await context.newPage();
    await first.clock.install();
    await second.clock.install();

    await login(first, user.userName, userPassword);
    // The second tab gets the access token from the first one (no new login, no refresh).
    const refreshes = countRefreshes(context);
    await second.goto('/');
    await expect(second.getByTestId('user-display-name')).toHaveText(user.displayName);
    expect(refreshes.requests).toHaveLength(0);

    await Promise.all([first.clock.fastForward(pastTheExpiry), second.clock.fastForward(pastTheExpiry)]);
    await Promise.all([openAccount(first), openAccount(second)]);

    await expectAccountLoaded(first, user);
    await expectAccountLoaded(second, user);
    expect(refreshes.requests).toHaveLength(1);
    expect((await refreshes.requests[0].response())?.status()).toBe(200);

    // The Session was not revoked for reuse: the rotated refresh token still works in both tabs.
    await Promise.all([openHome(first), openHome(second)]);
    await Promise.all([first.clock.fastForward(pastTheExpiry), second.clock.fastForward(pastTheExpiry)]);
    await Promise.all([openAccount(first), openAccount(second)]);
    await expectAccountLoaded(first, user);
    await expectAccountLoaded(second, user);
    expect(refreshes.requests).toHaveLength(2);
    expect((await refreshes.requests[1].response())?.status()).toBe(200);
    await expect(first).toHaveURL(/\/account$/);
    await expect(second).toHaveURL(/\/account$/);
  });

  test('una recarga conserva la sesión: canjea el refresh token una vez', async ({ page, context }) => {
    await login(page, user.userName, userPassword);
    const refreshes = countRefreshes(context);

    await page.goto('/account');
    await expectAccountLoaded(page, user);
    expect(refreshes.requests).toHaveLength(1);
    expect((await refreshes.requests[0].response())?.status()).toBe(200);
  });
});

// page.route does not see the requests that the service worker forwards: it is blocked here.
test.describe('Refresco tras un 401 del servidor', () => {
  test.use({ serviceWorkers: 'block' });

  let user: CreatedUser;

  test.beforeAll(async () => {
    user = await createActiveUser('user', 'e2e-refresco-401');
  });

  test('si el servidor rechaza el token (401) la PWA refresca y repite la petición', async ({ page, context }) => {
    await login(page, user.userName, userPassword);
    const refreshes = countRefreshes(context);

    const bearers: string[] = [];
    await page.route('**/api/me/sessions', async (route) => {
      bearers.push(route.request().headers()['authorization'] ?? '');
      if (bearers.length === 1) await route.fulfill({ status: 401, body: '' });
      else await route.continue();
    });

    await openAccount(page);
    await expectAccountLoaded(page, user);

    expect(refreshes.requests).toHaveLength(1);
    expect(bearers).toHaveLength(2);
    expect(bearers[0]).toMatch(/^Bearer /);
    expect(bearers[1]).toMatch(/^Bearer /);
    expect(bearers[1]).not.toBe(bearers[0]);
  });
});
