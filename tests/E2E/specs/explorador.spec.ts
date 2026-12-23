import { randomUUID } from 'node:crypto';
import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { createSpace, uniqueName } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api, childId, createFolder, jpeg, setAce, trashAndPurge, waitForThumbnail } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';
import { uploadFiles } from '../support/uploads';

// Issue 0154: Espacios, folders, «Compartido conmigo» and trimmed breadcrumbs.
const main = (page: Page) => page.getByRole('main');
const rows = (page: Page) => main(page).getByTestId('node-row');
const names = (page: Page) => main(page).getByTestId('node-name');
const crumbItems = (page: Page) => page.getByRole('navigation', { name: 'Ruta de navegación' }).getByRole('listitem');
const crumbs = (...labels: string[]) => labels.map((label) => new RegExp(`^\\s*${label}\\s*›?\\s*$`));
const unreadable = 'No existe o no tienes acceso';

async function userWithToken(prefix: string) {
  const user = await createActiveUser('user', prefix);
  return { ...user, token: await accessTokenFor(user.userName, userPassword), root: await personalRootNodeId(user.userName) };
}

async function spaceName(token: string, rootNodeId: string): Promise<string> {
  const spaces = (await (await api(token, 'GET', '/api/spaces')).json()) as { name: string; rootNodeId: string }[];
  return spaces.find((s) => s.rootNodeId === rootNodeId)!.name;
}

async function expectAccessibleInBothThemes(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

test.describe('Explorador de Espacios y carpetas @mobile', () => {
  test('navegar por un Espacio con miniaturas y migas', async ({ page }) => {
    test.setTimeout(150_000);
    const lucia = await userWithToken('lucia');
    const trips = await createFolder(lucia.token, lucia.root, 'Viajes');
    const year = await createFolder(lucia.token, trips, '2024');
    await login(page, lucia.userName, userPassword);
    const photos = ['playa.jpg', 'monte.jpg', 'rio.jpg'];
    const colors = ['#c0392b', '#27ae60', '#2980b9'];
    const files = await Promise.all(photos.map(async (path, i) => ({ path, content: await jpeg(page, colors[i]) })));
    await uploadFiles(lucia.token, year, files, 3);
    for (const photo of photos) await waitForThumbnail(lucia.token, await childId(lucia.token, year, photo));
    const name = await spaceName(lucia.token, lucia.root);

    const permissionRequests: string[] = [];
    page.on('request', (request) => {
      if (request.url().includes('/permissions/mine')) permissionRequests.push(request.url());
    });
    await page.goto('/files');
    await expect(main(page).getByTestId('space-card').first()).toBeVisible();
    await expectAccessibleInBothThemes(page, '/files');
    await main(page).getByRole('link', { name, exact: true }).click();
    await names(page).filter({ hasText: 'Viajes' }).click();
    await names(page).filter({ hasText: '2024' }).click();

    await expect(names(page)).toHaveText(['monte.jpg', 'playa.jpg', 'rio.jpg']);
    await expect(crumbItems(page)).toHaveText(crumbs(name, 'Viajes', '2024'));
    const thumbnails = rows(page).locator('img');
    await expect(thumbnails).toHaveCount(3);
    for (const image of await thumbnails.all()) {
      await expect.poll(() => image.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0);
      await expect(image).toHaveAttribute('src', /^blob:/);
    }
    // Permissions are asked for the folder on screen only, never for its children.
    const folders = [lucia.root, trips, year].map((id) => `/api/nodes/${id}/permissions/mine`);
    expect(permissionRequests.filter((url) => !folders.some((folder) => url.endsWith(folder)))).toEqual([]);
    await expectAccessibleInBothThemes(page, 'una carpeta');
  });

  test('carpeta grande: se cargan por páginas y el DOM solo tiene las filas visibles', async ({ page, isMobile }) => {
    test.skip(isMobile, 'Preparar 2000 ficheros una vez basta');
    test.setTimeout(600_000);
    const lucia = await userWithToken('lucia');
    const big = await createFolder(lucia.token, lucia.root, 'Grande');
    const byte = Buffer.from('x');
    await uploadFiles(
      lucia.token,
      big,
      Array.from({ length: 2000 }, (_, i) => ({ path: `f${String(i).padStart(4, '0')}.txt`, content: byte })),
      4,
    );
    await login(page, lucia.userName, userPassword);
    const pages: string[] = [];
    page.on('request', (request) => {
      if (request.url().includes(`/api/nodes/${big}/children`)) pages.push(request.url());
    });

    await page.goto(`/files/${big}`);
    await expect(names(page).first()).toHaveText('f0000.txt');
    expect(pages.length).toBeLessThanOrEqual(2);
    const viewport = main(page).locator('cdk-virtual-scroll-viewport');
    let mostRows = 0;
    await expect
      .poll(
        async () => {
          await viewport.evaluate((element) => element.scrollTo({ top: element.scrollHeight }));
          mostRows = Math.max(mostRows, await rows(page).count());
          return names(page).filter({ hasText: 'f1999.txt' }).count();
        },
        { timeout: 90_000, intervals: [100] },
      )
      .toBe(1);
    expect(mostRows).toBeLessThan(60);
    expect(pages.length).toBeGreaterThanOrEqual(10);
    expect(new Set(pages).size).toBe(pages.length);
  });

  test('compartido conmigo: las migas no dicen los nombres que no puede leer', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const trips = await createFolder(lucia.token, lucia.root, 'Viajes');
    const year = await createFolder(lucia.token, trips, '2024');
    const pablo = await createActiveUser('user', 'pablo');
    await setAce(lucia.token, year, pablo.id, { allow: ['read'] });
    const name = await spaceName(lucia.token, lucia.root);

    await login(page, pablo.userName, userPassword);
    await page.goto('/shared');
    await expect(main(page).getByTestId('shared-row')).toHaveCount(1);
    await expectAccessibleInBothThemes(page, '/shared');
    await main(page).getByRole('link', { name: '2024', exact: true }).click();

    await expect(page.getByRole('heading', { level: 1 })).toHaveText('2024');
    await expect(crumbItems(page).last()).toHaveText(/2024/);
    await expect(crumbItems(page).first()).toHaveText(/…/);
    await expect(main(page)).not.toContainText('Viajes');
    await expect(main(page)).not.toContainText(name);
    await main(page).getByTestId('up').click();
    await expect(page).toHaveURL(/\/shared$/);
  });

  test('los hijos sin read no aparecen y su URL responde como un id inexistente', async ({ page }) => {
    const owner = await createActiveUser('user', 'ana');
    const pablo = await createActiveUser('user', 'pablo');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const family = await createSpace(root, uniqueName('Familia'), owner.id);
    const ownerToken = await accessTokenFor(owner.userName, userPassword);
    const secret = await createFolder(ownerToken, family.rootNodeId, 'Privado');
    await createFolder(ownerToken, family.rootNodeId, 'Publico');
    await setAce(root, family.rootNodeId, pablo.id, { allow: ['read'] });
    await setAce(root, secret, pablo.id, { deny: ['read'] });

    await login(page, pablo.userName, userPassword);
    await page.goto(`/files/${family.rootNodeId}`);
    await expect(names(page)).toHaveText(['Publico']);

    const notice = page.locator('dc-notice');
    for (const id of [secret, randomUUID()]) {
      await page.goto(`/files/${id}`);
      await expect(notice.getByText(unreadable, { exact: true })).toBeVisible();
      await expect(page).toHaveURL(/\/files$/);
    }
  });

  test('una carpeta purgada por otra sesión vuelve al nivel anterior al refrescar', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const trips = await createFolder(lucia.token, lucia.root, 'Viajes');
    const year = await createFolder(lucia.token, trips, '2024');
    await login(page, lucia.userName, userPassword);
    await page.goto(`/files/${year}`);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('2024');

    await trashAndPurge(lucia.token, year);
    await page.reload();

    await expect(page.locator('dc-notice').getByText(unreadable, { exact: true })).toBeVisible();
    await expect(page).toHaveURL(new RegExp(`/files/${trips}$`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Viajes');
  });

  test('un HEIC sin miniatura muestra el icono genérico', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    const folder = await createFolder(lucia.token, lucia.root, 'Fotos');
    await uploadFiles(lucia.token, folder, [{ path: 'IMG_1.heic', content: Buffer.from('not really a heic') }]);
    await login(page, lucia.userName, userPassword);
    const asked = page.waitForResponse((response) => response.url().includes('/thumbnail'));
    await page.goto(`/files/${folder}`);

    await expect(names(page)).toHaveText(['IMG_1.heic']);
    expect((await asked).status()).toBe(404);
    await expect(rows(page).locator('app-node-icon')).toBeVisible();
    await expect(rows(page).locator('img')).toHaveCount(0);
  });
});
