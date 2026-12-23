import { expect, type Page } from '@playwright/test';
import { addGroupMember, assignSpaceToAdmin, assignUserToAdmin, createGroup, createSpace, grantGroupRead } from './authorization';
import { pwaUrl } from './config';
import { linkDevice } from './devices';
import { expectLiteral, expectNoInjection, newTag, reveal } from './hostile';
import { acceptInvitation, accessTokenFor, createActiveUser, superadmin, userPassword } from './identity';
import { createJob, jobBody } from './jobs';
import { api, createFolder, jpeg, setAce } from './nodes';
import { login } from './pages';
import { syncRun, uploadingRun } from './runs';
import { uploadFiles } from './uploads';

/**
 * One world where every entity carries the same hostile payload, and one walk over every screen of E5 that shows those
 * names (issue 0175). The walk drives the names spec and the service worker spec.
 */
const newPassword = 'Otra-grapa-de-bateria-2026';
/** More than `MinSourceFiles` (50): deleting all of them holds the deletions back. */
const backedUp = 60;

export async function buildWorld(page: Page, payload: string) {
  const tag = newTag();
  // At most 52 characters (Device and group names admit 64); the tag is a word of its own, to search by it.
  const named = (kind: string) => `${payload} ${kind} ${tag}`;
  const names = {
    lucia: named('l'),
    pablo: named('p'),
    marta: named('m'),
    group: named('g'),
    space: named('s'),
    folder: named('c'),
    subfolder: named('h'),
    file: `${named('n')}.txt`,
    image: `${named('i')}.jpg`,
    trashed: `${named('t')}.txt`,
    device: named('d'),
    job: named('j'),
    source: named('o'),
    skipped: `${named('k')}.txt`,
  };
  const backedUpPaths = Array.from({ length: backedUp }, (_, i) => `${named('b')} ${String(i).padStart(2, '0')}.txt`);

  const lucia = await createActiveUser('user', 'e2e-lucia', names.lucia);
  const pablo = await createActiveUser('user', 'e2e-pablo', names.pablo);
  const marta = await createActiveUser('admin', 'e2e-marta', names.marta);
  const root = await accessTokenFor(superadmin.userName, superadmin.password);
  const bearer = await accessTokenFor(lucia.userName, userPassword);
  await assignUserToAdmin(root, marta.id, pablo.id);
  const group = await createGroup(root, names.group);
  await addGroupMember(root, group.id, pablo.id);
  const space = await createSpace(root, names.space, lucia.id);
  await assignSpaceToAdmin(root, marta.id, space.id);

  const folderId = await createFolder(bearer, space.rootNodeId, names.folder);
  const subfolderId = await createFolder(bearer, folderId, names.subfolder);
  const content = `contenido ${tag}`;
  const image = await jpeg(page, '#c33');
  await uploadFiles(bearer, folderId, [{ path: names.file, content: Buffer.from('primera') }]);
  await uploadFiles(bearer, folderId, [
    { path: names.file, content: Buffer.from(content) },
    { path: names.image, content: image },
    { path: names.trashed, content: Buffer.from('a la papelera') },
  ]);
  const children = await api(bearer, 'GET', `/api/nodes/${folderId}/children?limit=200`);
  const items = ((await children.json()) as { items: { id: string; name: string }[] }).items;
  const trashedId = items.find((item) => item.name === names.trashed)!.id;
  const trashed = await api(bearer, 'DELETE', `/api/nodes/${trashedId}`);
  expect(trashed.status, 'send to the trash').toBe(200);
  await setAce(bearer, folderId, pablo.id, { allow: ['read'] });
  await grantGroupRead(bearer, folderId, group.id);

  // The Job copies into a folder of the shared Space; a linux path admits every character of the payloads.
  const targetId = await createFolder(bearer, space.rootNodeId, 'Copias');
  const device = await linkDevice(bearer, names.device, 'linux');
  const body = jobBody(device.device_id, targetId, names.job, `/srv/${named('r')}`);
  const jobId = await createJob(bearer, { ...body, sources: [{ name: names.source, clientPath: body.sources[0].clientPath }], deleteMode: 'propagate' });
  await uploadFiles(bearer, targetId, [{ path: 'semilla.txt', content: Buffer.from(content) }]);
  const source = names.source;
  const runId = await syncRun(device.access_token, jobId, backedUpPaths, [], content, {
    source,
    clientIssues: [{ source, path: names.skipped, code: 'client_file_locked' }],
  });
  await syncRun(device.access_token, jobId, [], backedUpPaths, content, { source });
  // A Run that stays uploading holds quota, which the quota screen lists with the Device, the Job and the user.
  const owner = { user: lucia, bearer, deviceId: device.device_id, deviceToken: device.access_token, targetId, spaceName: names.space };
  await uploadingRun(owner, jobId, [`${named('u')}.txt`], 1024 * 1024, source);

  return { tag, names, lucia, pablo, marta, group, space, folderId, subfolderId, jobId, runId, deviceId: device.device_id, backedUpPaths };
}

export type World = Awaited<ReturnType<typeof buildWorld>>;

const main = (page: Page) => page.getByRole('main');
const dialog = (page: Page) => page.getByRole('dialog');

async function signOut(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'Cerrar sesión', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible();
}

async function heading(page: Page, findings: string[], screen: string, name: string): Promise<void> {
  await expectLiteral(page, findings, screen, page.getByRole('heading', { level: 1 }), name);
}

/**
 * Walks every screen as the owner, as the superadmin and as the person the Space is shared with. Each step asserts that
 * the screen showed the literal hostile name and that nothing ran. Returns the screens it went through.
 */
export async function tour(page: Page, world: World, findings: string[]): Promise<string[]> {
  const { names, tag } = world;
  const visited: string[] = [];
  const shows = async (screen: string, testId: string, name: string) => {
    await expectLiteral(page, findings, screen, page.getByTestId(testId), name);
    visited.push(screen);
  };
  const titled = async (screen: string, name: string) => {
    await heading(page, findings, screen, name);
    visited.push(screen);
  };
  const literal = async (screen: string, target: ReturnType<Page['locator']>, name: string) => {
    await expectLiteral(page, findings, screen, target, name);
    visited.push(screen);
  };
  const actions = async (name: string, item: string) => {
    await page.getByRole('button', { name: `Acciones de ${name}`, exact: true }).click();
    await page.getByRole('menuitem', { name: item, exact: true }).click();
  };
  const close = async () => {
    await dialog(page).getByRole('button', { name: 'Cerrar', exact: true }).click();
    await expect(dialog(page)).toBeHidden();
  };

  // A step that cannot find its control fails in seconds, not with the timeout of the whole walk.
  page.setDefaultTimeout(20_000);

  // --- The owner ---
  await login(page, world.lucia.userName, userPassword);
  await literal('shell', page.getByTestId('user-display-name'), names.lucia);
  await page.goto('/files');
  await shows('spaces of /files', 'space-card', names.space);
  await page.goto(`/files/${world.folderId}`);
  await titled('explorer', names.folder);
  await shows('explorer rows: folder', 'node-name', names.subfolder);
  await shows('explorer rows: file', 'node-name', names.file);
  await page.goto(`/files/${world.subfolderId}`);
  await titled('subfolder', names.subfolder);
  await literal('breadcrumbs', page.locator('dc-breadcrumbs'), names.folder);
  await literal('breadcrumbs: Space', page.locator('dc-breadcrumbs'), names.space);

  await page.goto(`/files/${world.folderId}`);
  await actions(names.image, 'Vista previa');
  await expect(dialog(page).getByTestId('preview-image')).toHaveAttribute('alt', names.image);
  await literal('preview', dialog(page).getByRole('heading', { level: 2 }), names.image);
  await close();
  await actions(names.file, 'Versiones');
  await literal('Versions: title', dialog(page).getByRole('heading', { level: 2 }), names.file);
  await expect(dialog(page).getByTestId('version')).toHaveCount(2);
  await literal('Versions: author', dialog(page).getByTestId('version'), names.lucia);
  await close();

  await main(page).getByRole('button', { name: 'Compartir', exact: true }).click();
  await literal('share: title', dialog(page).getByRole('heading', { level: 2 }), names.folder);
  // An ACE names a person by user name, which admits no markup; the display name shows in the search and in «¿Por qué?».
  await expect(dialog(page).getByTestId('ace').filter({ hasText: world.pablo.userName })).toHaveCount(1);
  await literal('share: group ACE', dialog(page).getByTestId('ace'), names.group);
  await dialog(page).getByTestId('principal-search').fill(tag);
  await literal('share: search of people', dialog(page).getByTestId('principal-option'), names.marta);
  await dialog(page).getByRole('tab', { name: '¿Por qué?', exact: true }).click();
  // The other tab has a search box of its own: wait until it is gone.
  await expect(dialog(page).getByTestId('ace')).toHaveCount(0);
  await dialog(page).getByTestId('principal-search').fill(tag);
  await dialog(page).getByTestId('principal-option').filter({ hasText: names.pablo }).click();
  await literal('«¿Por qué?»', dialog(page).getByTestId('explanation'), names.pablo);
  await close();

  await main(page).getByRole('searchbox', { name: 'Buscar en esta carpeta' }).fill(tag);
  await shows('search', 'result-link', names.file);
  await titled('search: title', names.folder);

  await page.goto(`/files/${world.space.rootNodeId}/trash`);
  await shows('trash', 'trash-row', names.trashed);

  await page.goto(`/files/${world.folderId}`);
  await expect(main(page).getByTestId('node-name').filter({ hasText: names.file })).toHaveCount(1);
  const chooser = page.waitForEvent('filechooser');
  await main(page).getByRole('button', { name: 'Subir ficheros', exact: true }).click();
  await (await chooser).setFiles({ name: names.file, mimeType: 'text/plain', buffer: Buffer.from(`tercera ${tag}`) });
  await literal('upload conflict', dialog(page), names.file);
  await dialog(page).getByRole('radio', { name: 'Mantener ambos', exact: true }).check();
  await dialog(page).getByRole('button', { name: 'Continuar', exact: true }).click();
  const queue = page.getByRole('region', { name: 'Subidas', exact: true });
  await literal('upload queue', queue, names.file);
  await expect(queue).toContainText('guardado como');

  await page.goto('/devices');
  await shows('Devices', 'device-name', names.device);
  await page.goto(`/devices/${world.deviceId}/jobs`);
  await titled('Jobs of the Device', names.device);
  await shows('Jobs: row', 'job-row', names.job);
  await shows('Jobs: source', 'job-row', names.source);
  await page.goto(`/jobs/${world.jobId}`);
  await titled('Runs of the Job', names.job);
  await expect(page.getByTestId('pending-notice')).toBeVisible();
  await main(page).getByRole('button', { name: 'Revisar los ficheros', exact: true }).click();
  await shows('mass deletion: files', 'pending-items', names.source);
  await shows('mass deletion: paths', 'pending-items', world.backedUpPaths[0]);
  await page.goto(`/runs/${world.runId}`);
  await titled('Run report', names.job);
  await shows('Run report: file left out', 'run-issue', names.skipped);

  await page.goto('/account');
  await shows('account', 'profile-display-name', names.lucia);
  await signOut(page);

  // --- The superadmin ---
  await login(page, superadmin.userName, superadmin.password);
  await page.goto('/admin/users');
  await main(page).getByRole('searchbox', { name: 'Buscar' }).fill(tag);
  await main(page).getByRole('button', { name: 'Filtrar', exact: true }).click();
  await shows('users', 'user-row', names.lucia);
  await page.goto(`/admin/users/${world.marta.id}`);
  await titled('user detail', names.marta);
  await shows('admin assignments', 'assigned-space', names.space);
  await page.goto('/admin/groups');
  await reveal(page, page.getByTestId('group-row').filter({ hasText: names.group }));
  await shows('groups', 'group-row', names.group);
  await page.goto(`/admin/groups/${world.group.id}`);
  await titled('group detail', names.group);
  await shows('group members', 'group-member', names.pablo);
  await page.goto('/admin/spaces');
  await reveal(page, page.getByTestId('space-row').filter({ hasText: names.space }));
  await shows('Spaces of administration', 'space-row', names.space);
  await shows('Spaces of administration: owner', 'space-row', names.lucia);
  // The options of a closed select are not visible: its text is read instead.
  await expect(page.getByRole('combobox', { name: 'Propietario', exact: true }).locator('option', { hasText: names.lucia })).toHaveCount(1);
  await page.goto(`/admin/spaces/${world.space.id}`);
  await titled('Space detail', names.space);
  await shows('Space detail: owner', 'space-owner', names.lucia);

  // Reservations and health name a person by user name, not by display name.
  await page.goto('/admin/quotas');
  await reveal(page, page.getByTestId('quota-row').filter({ hasText: names.space }));
  await shows('quotas: Spaces', 'quota-row', names.space);
  await shows('quotas: reservations', 'reservation', names.job);
  await shows('quotas: reservation Device', 'reservation', names.device);
  await shows('quotas: reservation Space', 'reservation', names.space);
  await page.getByRole('tab', { name: 'Usuarios', exact: true }).click();
  await reveal(page, page.getByTestId('quota-row').filter({ hasText: names.lucia }));
  await shows('quotas: users', 'quota-row', names.lucia);

  await page.goto(`/admin/audit?action=storage.node.created&nodeId=${world.folderId}`);
  await shows('audit: list', 'audit-row-principal', names.lucia);
  await page.getByTestId('audit-row').first().click();
  await literal('audit: detail', dialog(page), names.lucia);
  await dialog(page).getByRole('button', { name: 'Cerrar', exact: true }).click();

  await page.goto('/admin/health');
  await shows('health: Device', 'health-device', names.device);
  await shows('health: Job', 'health-device', names.job);
  await signOut(page);

  // --- The person it is shared with, right after an admin reset their password ---
  const martaBearer = await accessTokenFor(world.marta.userName, userPassword);
  const reset = await fetch(`${pwaUrl}/api/admin/users/${world.pablo.id}/password-reset`, {
    method: 'POST',
    headers: { authorization: `Bearer ${martaBearer}` },
  });
  expect(reset.status, 'password reset by the admin').toBe(201);
  await acceptInvitation(((await reset.json()) as { resetUrl: string }).resetUrl, newPassword);
  await login(page, world.pablo.userName, newPassword);
  const notice = page.getByRole('alertdialog', { name: 'Aviso de seguridad', exact: true });
  await literal('password reset notice', notice, names.marta);
  await notice.getByRole('button', { name: 'Entendido', exact: true }).click();
  await expect(notice).toBeHidden();
  await page.goto('/account');
  await literal('security activity', page.getByRole('region', { name: 'Actividad de seguridad' }), names.marta);
  await page.goto('/shared');
  await shows('shared with me', 'shared-row', names.folder);
  await expectNoInjection(page, findings, 'end of the walk');
  return visited;
}
