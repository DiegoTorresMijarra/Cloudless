import type { Browser, Locator, Page } from '@playwright/test';
import { expectNoA11yViolations } from '../support/axe';
import { addGroupMember, createGroup, createSpace, uniqueName } from '../support/authorization';
import { expect, test } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api, createFolder, setAce } from '../support/nodes';
import { login } from '../support/pages';

type User = Awaited<ReturnType<typeof createActiveUser>>;

const main = (page: Page) => page.getByRole('main');
const dialog = (page: Page, name: string) => page.getByRole('dialog', { name: `Compartir ${name}`, exact: true });
const aces = (panel: Locator) => panel.getByTestId('ace');
const box = (panel: Locator, label: string) => panel.getByRole('checkbox', { name: label, exact: true });
const save = (panel: Locator) => panel.getByRole('button', { name: 'Guardar', exact: true });

const MOVE_AND_DELETE = 'Quien pueda mover y borrar también podrá llevárselo a otro Espacio en el que pueda escribir';
const MOVE_ONLY = 'Podrá reorganizarlo dentro de este Espacio, pero no sacarlo a otro';

/** A user that owns a Space, with a token. */
async function spaceOwner(prefix = 'lucia') {
  const root = await accessTokenFor(superadmin.userName, superadmin.password);
  const owner = await createActiveUser('user', prefix);
  const spaceName = uniqueName('Viajes');
  const space = await createSpace(root, spaceName, owner.id);
  const token = await accessTokenFor(owner.userName, userPassword);
  return { owner, token, space, spaceName, root };
}

async function openShare(page: Page, nodeId: string, name: string): Promise<Locator> {
  await page.goto(`/files/${nodeId}`);
  await main(page).getByRole('button', { name: 'Compartir', exact: true }).click();
  const panel = dialog(page, name);
  await expect(panel.getByRole('heading', { name: 'Permisos de esta carpeta', exact: true })).toBeVisible();
  return panel;
}

async function pick(panel: Locator, name: string): Promise<void> {
  await panel.getByRole('textbox', { name: 'Persona o grupo', exact: true }).fill(name);
  await panel.getByTestId('principal-option').filter({ hasText: name }).click();
}

async function userPage(browser: Browser, user: User): Promise<Page> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await login(page, user.userName, userPassword);
  return page;
}

test.describe('compartir (0162)', () => {
  test('lucia comparte su Espacio con un grupo como Lector y «¿Por qué?» lo explica', async ({ page, browser }) => {
    const { owner, space, spaceName, root } = await spaceOwner();
    const pablo = await createActiveUser('user', 'pablo');
    const family = uniqueName('Familia');
    const group = await createGroup(root, family);
    await addGroupMember(root, group.id, pablo.id);
    await login(page, owner.userName, userPassword);

    const panel = await openShare(page, space.rootNodeId, spaceName);
    await pick(panel, family);
    await panel.getByRole('button', { name: 'Lector', exact: true }).click();
    await save(panel).click();
    await expect(aces(panel)).toHaveCount(1);
    await expect(aces(panel)).toContainText(family);
    await expectNoA11yViolations(page, 'compartir (claro)');
    await page.emulateMedia({ colorScheme: 'dark' });
    await expectNoA11yViolations(page, 'compartir (oscuro)');

    await panel.getByRole('tab', { name: '¿Por qué?', exact: true }).click();
    await expect(panel.getByRole('tabpanel', { name: '¿Por qué?', exact: true })).toBeVisible();
    await pick(panel, pablo.userName);
    const write = panel.locator('[data-testid="explain-action"][data-action="write"]');
    await expect(write).toContainText('no permitido');
    await expect(write).toContainText('no lo concede la ACE');
    await expect(panel.getByTestId('explanation')).toContainText(`Decide: ${spaceName}`);
    await expectNoA11yViolations(page, 'por qué (oscuro)');

    const other = await userPage(browser, pablo);
    await other.goto('/shared');
    await expect(main(other)).toContainText(spaceName);
    await other.context().close();
  });

  // page.route does not see the requests that the service worker forwards: it is blocked here.
  test.describe(() => {
    test.use({ serviceWorkers: 'block' });

    test('tras un guardado fallido con teclado el foco no se pierde', async ({ page }) => {
      const { owner, space, spaceName } = await spaceOwner();
      const pablo = await createActiveUser('user', 'pablo');
      await login(page, owner.userName, userPassword);
      const panel = await openShare(page, space.rootNodeId, spaceName);
      await pick(panel, pablo.userName);
      await panel.getByRole('button', { name: 'Lector', exact: true }).click();
      await page.route('**/api/nodes/*/acl/entries/**', (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{}' }));

      // Disabled until the template is rendered: focusing it earlier does nothing.
      await expect(save(panel)).toBeEnabled();
      await save(panel).focus();
      await expect(save(panel)).toBeFocused();
      await page.keyboard.press('Enter');
      await expect(panel.getByRole('alert')).toBeVisible();
      await expect(save(panel)).toBeEnabled();
      await expect(save(panel)).toBeFocused();
    });
  });

  test.describe(() => {
    test.use({ serviceWorkers: 'block' });

    test('tras fallar «Quitar» o «sin herencia» con teclado el foco no se pierde', async ({ page }) => {
      const { owner, token, space } = await spaceOwner();
      const media = await createFolder(token, space.rootNodeId, 'Media');
      const pablo = await createActiveUser('user', 'pablo');
      await setAce(token, media, pablo.id, { allow: ['read'] });
      await login(page, owner.userName, userPassword);
      const panel = await openShare(page, media, 'Media');
      await page.route(/\/api\/nodes\/[^/]+\/acl\//, (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{}' }));

      const remove = panel.getByRole('button', { name: `Quitar el acceso de ${pablo.userName}`, exact: true });
      await expect(remove).toBeEnabled();
      await remove.focus();
      await page.keyboard.press('Enter');
      const confirmRemove = page.getByRole('button', { name: 'Quitar', exact: true });
      await confirmRemove.press('Enter');
      await expect(panel.getByRole('alert')).toBeVisible();
      await expect(remove).toBeEnabled();
      await expect(remove).toBeFocused();

      const cut = panel.getByTestId('inheritance-cut');
      await cut.focus();
      await page.keyboard.press('Space');
      await page.getByRole('button', { name: 'Cortar la herencia', exact: true }).press('Enter');
      await expect(panel.getByRole('alert')).toBeVisible();
      await expect(cut).toBeEnabled();
      await expect(cut).toBeFocused();
    });
  });

  test('en una carpeta compartida con «admin», sin acceso al padre, no se la trata como raíz (0164)', async ({ page }) => {
    const { token, space, spaceName } = await spaceOwner();
    const media = await createFolder(token, space.rootNodeId, 'Media');
    const trips = await createFolder(token, media, 'Viajes');
    const pablo = await createActiveUser('user', 'pablo');
    await setAce(token, trips, pablo.id, { allow: ['read', 'share', 'admin'] });
    await login(page, pablo.userName, userPassword);

    const panel = await openShare(page, trips, 'Viajes');
    await expect(panel.getByTestId('inheritance-cut')).toBeVisible();
    await panel.getByRole('button', { name: 'Cerrar', exact: true }).click();
    await expect(main(page).getByRole('button', { name: 'Política de versionado', exact: true })).toBeVisible();
    await expect(main(page).getByRole('link', { name: 'Papelera', exact: true })).toHaveCount(0);
    // «Subir» leads out of a folder whose parent cannot be seen.
    await expect(main(page).getByRole('link', { name: 'Subir un nivel', exact: true })).toHaveAttribute('href', '/shared');

    // The root of a Space, for its owner, stays as it was.
    const other = await page.context().browser()!.newContext();
    const ownerPage = await other.newPage();
    const owner = await createActiveUser('user', 'ana');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const ownName = uniqueName(spaceName);
    const own = await createSpace(root, ownName, owner.id);
    await login(ownerPage, owner.userName, userPassword);
    const rootPanel = await openShare(ownerPage, own.rootNodeId, ownName);
    await expect(rootPanel.getByTestId('inheritance-cut')).toHaveCount(0);
    await rootPanel.getByRole('button', { name: 'Cerrar', exact: true }).click();
    await expect(main(ownerPage).getByRole('link', { name: 'Papelera', exact: true })).toBeVisible();
    await expect(main(ownerPage).getByRole('button', { name: 'Política de versionado', exact: true })).toHaveCount(0);
    await other.close();
  });

  test('dos pestañas: la segunda recibe el aviso y no pierde lo que editaba', async ({ page, context }) => {
    const { owner, space, spaceName } = await spaceOwner();
    const pablo = await createActiveUser('user', 'pablo');
    const ana = await createActiveUser('user', 'ana');
    await login(page, owner.userName, userPassword);
    const first = await openShare(page, space.rootNodeId, spaceName);
    const secondPage = await context.newPage();
    const second = await openShare(secondPage, space.rootNodeId, spaceName);

    await pick(second, ana.userName);
    await box(second, 'Permitir: Leer').check();
    await pick(first, pablo.userName);
    await box(first, 'Permitir: Leer').check();
    await save(first).click();
    await expect(aces(first)).toHaveCount(1);

    await save(second).click();
    await expect(second.getByRole('alert')).toContainText('Otra persona lo cambió; revisa los datos');
    await expect(aces(second)).toContainText([pablo.userName]);
    await expect(box(second, 'Permitir: Leer')).toBeChecked();
    await save(second).click();
    await expect(aces(second)).toHaveCount(2);
  });

  test('no puede conceder más de lo que tiene ni tocar su propia ACE', async ({ page }) => {
    const { token, space } = await spaceOwner();
    const media = await createFolder(token, space.rootNodeId, 'Media');
    const photos = await createFolder(token, media, 'Fotos');
    const pablo = await createActiveUser('user', 'pablo');
    const ana = await createActiveUser('user', 'ana');
    await setAce(token, media, pablo.id, { allow: ['read', 'share', 'write'] });
    await login(page, pablo.userName, userPassword);

    const own = await openShare(page, media, 'Media');
    await expect(aces(own)).toContainText([pablo.userName]);
    await expect(own.getByRole('button', { name: `Editar los permisos de ${pablo.userName}`, exact: true })).toHaveCount(0);
    await expect(own.getByRole('button', { name: `Quitar el acceso de ${pablo.userName}`, exact: true })).toHaveCount(0);
    const forced = await api(await accessTokenFor(pablo.userName, userPassword), 'PUT', `/api/nodes/${media}/acl/entries/user/${pablo.id}`, { allow: ['read'] });
    expect(forced.status).toBe(403);
    expect(((await forced.json()) as { code: string }).code).toBe('ace_affects_self');

    const panel = await openShare(page, photos, 'Fotos');
    await expect(panel.getByTestId('inherited')).toContainText('Heredado de Media');
    await pick(panel, ana.userName);
    await box(panel, 'Permitir: Escribir').check();
    // The owner takes «write» away while the dialog is open: the server has the last word.
    await setAce(token, media, pablo.id, { allow: ['read', 'share'] });
    await save(panel).click();
    await expect(panel.getByRole('alert')).toContainText('No puedes conceder ni quitar permisos que tú no tienes');
    await expect(aces(panel)).toHaveCount(0);
    const acl = (await (await api(token, 'GET', `/api/nodes/${photos}/acl`)).json()) as { entries: unknown[] };
    expect(acl.entries).toHaveLength(0);
  });

  test('@mobile los errores de guardar y de la herencia quedan a la vista', async ({ page }) => {
    const { owner, token, space } = await spaceOwner();
    const media = await createFolder(token, space.rootNodeId, 'Media');
    const pablo = await createActiveUser('user', 'pablo');
    const ana = await createActiveUser('user', 'ana');
    await login(page, owner.userName, userPassword);
    const panel = await openShare(page, media, 'Media');
    await pick(panel, ana.userName);
    await box(panel, 'Permitir: Leer').check();

    await setAce(token, media, pablo.id, { allow: ['read'] });
    await save(panel).click();
    await expect(aces(panel)).toContainText([pablo.userName]);
    await expect(panel.getByRole('alert')).toContainText('Otra persona lo cambió; revisa los datos');
    await expect(panel.getByRole('alert')).toBeInViewport();

    await setAce(token, media, pablo.id, { allow: ['read', 'write'] });
    const cut = panel.getByTestId('inheritance-cut');
    await cut.evaluate((element) => element.scrollIntoView({ block: 'start' }));
    await cut.press('Space');
    await page.getByRole('button', { name: 'Cortar la herencia', exact: true }).click();
    await expect(aces(panel)).toContainText(['Escribir']);
    await expect(panel.getByRole('alert')).toContainText('Otra persona lo cambió; revisa los datos');
    await expect(panel.getByRole('alert')).toBeInViewport();
  });

  test('@mobile con el teclado: avisos de mover, «¿Por qué?» y el diálogo cabe en la pantalla', async ({ page }) => {
    const { owner, space, spaceName } = await spaceOwner();
    const pablo = await createActiveUser('user', 'pablo');
    await login(page, owner.userName, userPassword);
    await page.goto(`/files/${space.rootNodeId}`);
    await main(page).getByRole('button', { name: 'Compartir', exact: true }).press('Enter');
    const panel = dialog(page, spaceName);
    await panel.getByRole('textbox', { name: 'Persona o grupo', exact: true }).pressSequentially(pablo.userName);
    await panel.getByTestId('principal-option').filter({ hasText: pablo.userName }).press('Enter');

    const warning = panel.getByTestId('move-warning');
    await panel.getByRole('button', { name: 'Editor', exact: true }).press('Enter');
    await expect(warning).toHaveText(MOVE_AND_DELETE);
    await box(panel, 'Permitir: Borrar').press('Space');
    await expect(warning).toHaveText(MOVE_ONLY);
    await box(panel, 'Permitir: Restaurar').press('Space');
    await box(panel, 'Permitir: Ver el historial').press('Space');
    await expectNoA11yViolations(page, 'compartir: editor');
    await page.emulateMedia({ colorScheme: 'dark' });
    await expectNoA11yViolations(page, 'compartir: editor (oscuro)');
    const overflow = await panel.evaluate((element) => Math.max(element.scrollWidth - element.clientWidth, document.documentElement.scrollWidth - innerWidth));
    expect(overflow).toBeLessThanOrEqual(0);
    await save(panel).press('Enter');
    await expect(aces(panel)).toContainText([pablo.userName]);

    await panel.getByRole('tab', { name: 'Permisos', exact: true }).press('ArrowRight');
    await expect(panel.getByRole('tabpanel', { name: '¿Por qué?', exact: true })).toBeVisible();
    await pick(panel, pablo.userName);
    await expect(panel.getByRole('textbox', { name: 'Persona o grupo', exact: true })).toBeFocused();
    const action = (name: string) => panel.locator(`[data-testid="explain-action"][data-action="${name}"]`);
    await expect(action('move')).toContainText('Mover: permitido');
    await expect(action('delete')).toContainText('no permitido (no lo concede la ACE)');
    await page.keyboard.press('Escape');
    await expect(panel).toHaveCount(0);
    await expect(main(page).getByRole('button', { name: 'Compartir', exact: true })).toBeFocused();
  });
});
