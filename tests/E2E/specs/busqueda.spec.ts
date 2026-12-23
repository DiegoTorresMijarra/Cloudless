import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures';
import { createSpace, uniqueName } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { childId, createFolder, setAce } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';
import { uploadFiles } from '../support/uploads';

// Issue 0156: search of files and folders by name in the open folder.
const main = (page: Page) => page.getByRole('main');
const field = (page: Page) => main(page).getByRole('searchbox', { name: 'Buscar en esta carpeta' });
const results = (page: Page) => main(page).getByTestId('result-link');
const byte = Buffer.from('x');

async function userWithToken(prefix: string) {
  const user = await createActiveUser('user', prefix);
  return { ...user, token: await accessTokenFor(user.userName, userPassword), root: await personalRootNodeId(user.userName) };
}

test.describe('Búsqueda en el explorador @mobile', () => {
  test('buscar en el Espacio y llegar a la carpeta con el fichero seleccionado, con teclado y axe', async ({ page }) => {
    test.setTimeout(120_000);
    const lucia = await userWithToken('lucia');
    await uploadFiles(lucia.token, lucia.root, [
      { path: 'Viajes/Playa 2023.jpg', content: byte },
      { path: 'Docs/playa.txt', content: byte },
    ]);
    await login(page, lucia.userName, userPassword);
    await page.goto(`/files/${lucia.root}`);

    await expect(field(page)).toBeVisible();
    await field(page).fill('playa');

    await expect(page).toHaveURL(new RegExp(`/files/${lucia.root}/search\\?q=playa$`));
    await expect(results(page)).toHaveCount(2);
    await expect(results(page).filter({ hasText: 'Playa 2023.jpg' })).toContainText('Viajes');
    await expect(results(page).filter({ hasText: 'playa.txt' })).toContainText('Docs');
    await expect(main(page).locator('[aria-live]').filter({ hasText: '2 resultados' })).toHaveCount(1);
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme });
      await expectNoA11yViolations(page, `resultados de búsqueda (${colorScheme})`);
    }

    await results(page).filter({ hasText: 'Playa 2023.jpg' }).focus();
    await page.keyboard.press('Enter');

    await expect(main(page).getByTestId('node-name')).toHaveText(['Playa 2023.jpg']);
    await expect(main(page).getByRole('checkbox', { name: 'Seleccionar Playa 2023.jpg', exact: true })).toBeChecked();
  });

  test('error, consulta corta: no se busca y se dice el mínimo', async ({ page }) => {
    const lucia = await userWithToken('lucia');
    await login(page, lucia.userName, userPassword);
    const searches: string[] = [];
    page.on('request', (request) => {
      if (request.url().includes('/search?')) searches.push(request.url());
    });
    await page.goto(`/files/${lucia.root}`);

    await expect(field(page)).toBeVisible();
    await field(page).fill('pl');

    await expect(main(page).getByText('Escribe al menos 3 caracteres')).toBeVisible();
    expect(searches).toEqual([]);
    await expect(page).toHaveURL(new RegExp(`/files/${lucia.root}$`));
  });

  test('permiso denegado: lo que no se puede leer no aparece, ni en las rutas', async ({ page }) => {
    test.setTimeout(120_000);
    const owner = await createActiveUser('user', 'lucia');
    const pablo = await createActiveUser('user', 'pablo');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const family = await createSpace(root, uniqueName('Familia'), owner.id);
    const ownerToken = await accessTokenFor(owner.userName, userPassword);
    const privado = await createFolder(ownerToken, family.rootNodeId, 'Privado');
    const files = await uploadFiles(ownerToken, family.rootNodeId, [
      { path: 'Privado/playa-secreta.jpg', content: byte },
      { path: 'Publico/playa.txt', content: byte },
    ]);
    expect(files).toHaveLength(2);
    await setAce(root, family.rootNodeId, pablo.id, { allow: ['read'] });
    await setAce(root, await childId(ownerToken, privado, 'playa-secreta.jpg'), pablo.id, { deny: ['read'] });

    await login(page, pablo.userName, userPassword);
    await page.goto(`/files/${family.rootNodeId}`);
    await expect(field(page)).toBeVisible();
    await field(page).fill('playa');

    await expect(results(page)).toHaveCount(1);
    await expect(results(page)).toContainText('playa.txt');
    await expect(main(page)).not.toContainText('playa-secreta');
    await expect(main(page)).not.toContainText('Privado');
  });
});
