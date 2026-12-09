import { test, expect } from '../support/fixtures';
import { assignUserToAdmin, createGroup, createSpace, grantGroupRead, statusOf, uniqueName } from '../support/authorization';
import { accessTokenFor, createActiveUser, superadmin, userPassword } from '../support/identity';
import { login } from '../support/pages';

// Issue 0095: groups screens (/admin/groups, /admin/groups/:id).
test.describe('Grupos', () => {
  test('el superadmin crea un grupo y añade a un usuario: aparece un miembro', async ({ page }) => {
    const pablo = await createActiveUser('user', 'e2e-pablo');
    const name = uniqueName('Familia');
    await login(page, superadmin.userName, superadmin.password);
    await page.goto('/admin/groups');
    await page.getByLabel('Nombre del nuevo grupo').fill(name);
    await page.getByRole('button', { name: 'Crear grupo' }).click();

    await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);
    await page.getByLabel('Añadir un usuario').selectOption({ label: pablo.userName });
    await page.getByRole('button', { name: 'Añadir', exact: true }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Miembro añadido' })).toBeVisible();
    await expect(page.getByTestId('group-member')).toHaveCount(1);
    await expect(page.getByTestId('group-member')).toContainText(pablo.userName);
  });

  test('un admin ve solo sus grupos y solo puede añadir a sus usuarios asignados', async ({ page }) => {
    const marta = await createActiveUser('admin', 'e2e-marta');
    const pablo = await createActiveUser('user', 'e2e-pablo');
    const lucia = await createActiveUser('user', 'e2e-lucia');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    await assignUserToAdmin(root, marta.id, pablo.id);
    const familia = await createGroup(root, uniqueName('Familia'));
    const martaToken = await accessTokenFor(marta.userName, userPassword);
    const primos = await createGroup(martaToken, uniqueName('Primos'));

    await login(page, marta.userName, userPassword);
    await page.goto('/admin/groups');
    await expect(page.getByTestId('group-row').filter({ hasText: primos.name })).toHaveCount(1);
    await expect(page.getByTestId('group-row').filter({ hasText: familia.name })).toHaveCount(0);

    await page.getByRole('link', { name: primos.name }).click();
    // toHaveText retries until the candidates have loaded (allTextContents reads once and raced the request).
    const options = page.locator('#group-member-select option');
    await expect(options).toHaveText(['Elige un usuario', pablo.userName], { useInnerText: true });
    expect((await options.allTextContents()).join(' ')).not.toContain(lucia.userName);
  });

  test('un user no ve la pantalla de grupos y la API responde 403', async ({ page }) => {
    const user = await createActiveUser('user', 'e2e-sin-grupos');
    await login(page, user.userName, userPassword);
    await page.goto('/admin/groups');
    await expect(page).not.toHaveURL(/\/admin\/groups/);
    await expect(page.getByRole('heading', { level: 1, name: 'Grupos', exact: true })).toHaveCount(0);
    expect(await statusOf(await accessTokenFor(user.userName, userPassword), '/api/admin/groups')).toBe(403);
  });

  test('eliminar un grupo con permisos pide confirmación con el número de permisos y solo borra si se confirma', async ({ page }) => {
    const owner = await createActiveUser('user', 'e2e-dueno');
    const root = await accessTokenFor(superadmin.userName, superadmin.password);
    const space = await createSpace(root, uniqueName('Espacio'), owner.id);
    const group = await createGroup(root, uniqueName('Con permisos'));
    await grantGroupRead(root, space.rootNodeId, group.id);

    await login(page, superadmin.userName, superadmin.password);
    await page.goto('/admin/groups');
    await page.getByRole('link', { name: group.name }).click();
    await page.getByRole('button', { name: 'Eliminar grupo' }).click();
    await page.getByRole('alertdialog', { name: `¿Eliminar el grupo ${group.name}?` }).getByRole('button', { name: 'Eliminar' }).click();

    const withAces = page.getByRole('alertdialog', { name: `¿Eliminar el grupo ${group.name} con sus permisos?` });
    await expect(withAces).toContainText('1 permiso');
    await withAces.getByRole('button', { name: 'Cancelar' }).click();
    await expect(page).toHaveURL(/\/admin\/groups\/[0-9a-f-]+$/);
    expect(await statusOf(root, `/api/admin/groups/${group.id}`)).toBe(200);

    await page.getByRole('button', { name: 'Eliminar grupo' }).click();
    await page.getByRole('alertdialog', { name: `¿Eliminar el grupo ${group.name}?` }).getByRole('button', { name: 'Eliminar' }).click();
    await withAces.getByRole('button', { name: 'Eliminar con sus permisos' }).click();
    await expect(page).toHaveURL(/\/admin\/groups$/);
    expect(await statusOf(root, `/api/admin/groups/${group.id}`)).toBe(404);
  });

  test('nadie se añade a sí mismo: el superadmin no se ofrece como candidato', async ({ page }) => {
    const group = await createGroup(await accessTokenFor(superadmin.userName, superadmin.password), uniqueName('Sin yo'));
    await login(page, superadmin.userName, superadmin.password);
    await page.goto(`/admin/groups/${group.id}`);
    // Wait for the candidates to load (placeholder plus at least one user), or the negative check would pass on an empty list.
    const candidate = await createActiveUser('user', 'e2e-candidato');
    await page.reload();
    const select = page.locator('#group-member-select option');
    await expect(select.filter({ hasText: candidate.userName })).toHaveCount(1);
    const options = await select.allTextContents();
    expect(options.map((o) => o.trim())).not.toContain(superadmin.userName);
    await expect(page.getByTestId('group-member')).toHaveCount(0);
  });
});
