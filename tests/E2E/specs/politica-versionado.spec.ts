import type { Page } from '@playwright/test';
import { createSpace, uniqueName } from '../support/authorization';
import { expectNoA11yViolations } from '../support/axe';
import { expect, test } from '../support/fixtures';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { api, childId, createFolder, setAce } from '../support/nodes';
import { login } from '../support/pages';
import { personalRootNodeId } from '../support/storage';
import { uploadFiles } from '../support/uploads';

// Issue 0164: versioning policy of a folder and of a Space, trash days.
const main = (page: Page) => page.getByRole('main');
const panel = (page: Page, folder: string) => page.getByRole('dialog', { name: `Política de versionado de ${folder}`, exact: true });
const maxVersions = (scope: ReturnType<Page['getByRole']>) => scope.getByRole('textbox', { name: 'Máximo de Versiones', exact: true });

async function userWithDocs() {
  const user = await createActiveUser('user', 'lucia');
  const token = await accessTokenFor(user.userName, userPassword);
  const docs = await createFolder(token, await personalRootNodeId(user.userName), 'Docs');
  return { ...user, token, docs };
}

const policy = async (token: string, nodeId: string) => (await api(token, 'GET', `/api/nodes/${nodeId}/versioning`)).json();

async function openFolderPolicy(page: Page, folderId: string): Promise<void> {
  await page.goto(`/files/${folderId}`);
  const open = main(page).getByRole('button', { name: 'Política de versionado', exact: true });
  await expect(open).toBeVisible();
  await open.click();
}

const confirmation = (page: Page) => page.getByRole('alertdialog', { name: 'Se conservará menos historial', exact: true });

async function axeInBothThemes(page: Page, screen: string): Promise<void> {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expectNoA11yViolations(page, `${screen} (${colorScheme})`);
  }
}

test.describe('política de versionado (0164)', () => {
  test('la política propia de una carpeta se hereda, se distingue y se quita', async ({ page }) => {
    const user = await userWithDocs();
    await createFolder(user.token, user.docs, 'Facturas');
    await login(page, user.userName, userPassword);
    // The root folder of a Space is configured in Administration, not from the explorer.
    await page.goto(`/files/${await personalRootNodeId(user.userName)}`);
    await expect(main(page).getByRole('button', { name: 'Nueva carpeta', exact: true })).toBeVisible();
    await expect(main(page).getByRole('button', { name: 'Política de versionado', exact: true })).toHaveCount(0);

    await openFolderPolicy(page, user.docs);
    const dialog = panel(page, 'Docs');
    await expect(dialog.getByTestId('origin')).toHaveText('Heredada del Espacio');

    await maxVersions(dialog).fill('3');
    await dialog.getByRole('button', { name: 'Guardar la política propia', exact: true }).click();
    // The server asks for confirmation of any stricter policy, even with nothing to lose.
    await expect(confirmation(page)).toContainText('Ahora no se elimina ninguna Versión, pero desde ahora se conservará menos historial');
    await confirmation(page).getByRole('button', { name: 'Guardar', exact: true }).click();
    await expect(dialog.getByRole('status')).toContainText('Política guardada');
    await expect(dialog.getByTestId('origin')).toHaveText('Propia de esta carpeta');
    await expect(dialog.getByTestId('effective')).toContainText('3 Versiones');
    await dialog.getByRole('button', { name: 'Cerrar', exact: true }).click();

    await openFolderPolicy(page, await childId(user.token, user.docs, 'Facturas'));
    const inherited = panel(page, 'Facturas');
    await expect(inherited.getByTestId('origin')).toHaveText('Heredada de «Docs»');
    await expect(inherited.getByTestId('effective')).toContainText('3 Versiones');
    await inherited.getByRole('button', { name: 'Cerrar', exact: true }).click();

    await openFolderPolicy(page, user.docs);
    await dialog.getByRole('button', { name: 'Quitar la política propia', exact: true }).click();
    await expect(dialog.getByTestId('origin')).toHaveText('Heredada del Espacio');
    expect((await policy(user.token, user.docs)).override).toBeNull();
  });

  test('rebajar el máximo pide confirmación con el número del servidor y solo guarda si se confirma', async ({ page }) => {
    test.setTimeout(120_000);
    const user = await userWithDocs();
    for (let i = 0; i < 9; i++) {
      await uploadFiles(user.token, user.docs, [{ path: 'notas.txt', content: Buffer.alloc(1024, 97 + i) }]);
    }
    const lower = { enabled: true, maxVersions: 2, maxAgeDays: 90, confirm: false };
    const refused = await api(user.token, 'PUT', `/api/nodes/${user.docs}/versioning`, lower);
    expect(refused.status).toBe(409);
    const { affectedVersions } = await refused.json();
    expect(affectedVersions).toBeGreaterThan(1);

    await login(page, user.userName, userPassword);
    await openFolderPolicy(page, user.docs);
    const dialog = panel(page, 'Docs');
    await maxVersions(dialog).fill('2');
    await dialog.getByRole('button', { name: 'Guardar la política propia', exact: true }).click();
    await expect(confirmation(page)).toContainText(`Se eliminarán ${affectedVersions} Versiones en la próxima pasada`);
    await confirmation(page).getByRole('button', { name: 'Cancelar', exact: true }).click();
    await expect(maxVersions(dialog)).toHaveValue('2');
    expect((await policy(user.token, user.docs)).override).toBeNull();

    await dialog.getByRole('button', { name: 'Guardar la política propia', exact: true }).click();
    await confirmation(page).getByRole('button', { name: 'Guardar', exact: true }).click();
    await expect(dialog.getByRole('status')).toContainText('Política guardada');
    expect((await policy(user.token, user.docs)).override.maxVersions).toBe(2);
  });

  test('con teclado, un valor fuera de rango se avisa y el panel pasa axe @mobile', async ({ page }) => {
    const user = await userWithDocs();
    await login(page, user.userName, userPassword);
    await page.goto(`/files/${await personalRootNodeId(user.userName)}`);
    const trigger = main(page).getByRole('button', { name: 'Acciones de Docs', exact: true });
    await expect(trigger).toBeEnabled();
    await trigger.focus();
    await page.keyboard.press('Enter');
    const item = page.getByRole('menuitem', { name: 'Política de versionado', exact: true });
    await expect(item).toBeVisible();
    for (let i = 0; i < 12 && !(await item.evaluate((element) => element === document.activeElement)); i++) {
      await page.keyboard.press('ArrowDown');
    }
    await page.keyboard.press('Enter');
    const dialog = panel(page, 'Docs');
    await expect(dialog.getByTestId('origin')).toBeVisible();
    await maxVersions(dialog).focus();
    await page.keyboard.press('ControlOrMeta+a');
    await page.keyboard.type('5000');
    await expect(maxVersions(dialog)).toHaveAttribute('aria-invalid', 'true');
    await expect(dialog).toContainText('de 1 a 1000');
    await page.keyboard.press('Enter');
    await expect(dialog.getByRole('alert')).toContainText('La política no es válida');
    await axeInBothThemes(page, 'política de versionado');
    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    await expect(trigger).toBeFocused();
    expect((await policy(user.token, user.docs)).override).toBeNull();
  });

  test('sin admin no hay «Política de versionado» y la API responde 403', async ({ page }) => {
    const owner = await userWithDocs();
    await createFolder(owner.token, owner.docs, 'Facturas');
    const pablo = await createActiveUser('user', 'pablo');
    await setAce(owner.token, owner.docs, pablo.id, { allow: ['read', 'write'] });
    await login(page, pablo.userName, userPassword);
    await page.goto(`/files/${owner.docs}`);
    const trigger = main(page).getByRole('button', { name: 'Acciones de Facturas', exact: true });
    await trigger.click();
    await expect(page.getByRole('menuitem', { name: 'Descargar como ZIP', exact: true })).toBeVisible();
    await expect(page.getByRole('menuitem', { name: 'Política de versionado', exact: true })).toHaveCount(0);
    await page.keyboard.press('Escape');
    await expect(main(page).getByRole('button', { name: 'Política de versionado', exact: true })).toHaveCount(0);

    const token = await accessTokenFor(pablo.userName, userPassword);
    const response = await api(token, 'PUT', `/api/nodes/${owner.docs}/versioning`, { enabled: true, maxVersions: 1, maxAgeDays: null, confirm: true });
    expect(response.status).toBe(403);
  });

  test('en la administración del Espacio se guardan el versionado y los días de papelera', async ({ page }) => {
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const lucia = await createActiveUser('user', 'lucia');
    const name = uniqueName('Versionado');
    const space = await createSpace(root, name, lucia.id);
    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`/admin/spaces/${space.id}`);
    await expect(main(page).getByRole('heading', { name, exact: true, level: 1 })).toBeVisible();

    const days = page.getByRole('textbox', { name: 'Días en la papelera', exact: true });
    await expect(days).toHaveValue('30');
    await days.fill('7');
    await page.getByRole('button', { name: 'Guardar los días de papelera', exact: true }).click();
    await expect(main(page).getByRole('status').filter({ hasText: 'Días de papelera guardados' })).toHaveCount(1);

    const versions = page.getByRole('textbox', { name: 'Máximo de Versiones', exact: true });
    await expect(versions).toHaveValue('10');
    await versions.fill('5');
    await page.getByRole('button', { name: 'Guardar el versionado', exact: true }).click();
    await confirmation(page).getByRole('button', { name: 'Guardar', exact: true }).click();
    await expect(main(page).getByRole('status').filter({ hasText: 'Versionado guardado' })).toHaveCount(1);
    const saved = await (await api(root, 'GET', `/api/spaces/${space.id}`)).json();
    expect([saved.trashDays, saved.versioning.maxVersions]).toEqual([7, 5]);
    await axeInBothThemes(page, 'versionado y papelera del Espacio');
  });
});
