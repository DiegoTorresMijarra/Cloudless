import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../../core/auth/auth.service';
import { Me } from '../../../shared/api/identity-api';
import { UserDetail } from '../../../shared/api/user-admin-api';
import { settle, submit, text, type } from '../../form-testing';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { UserDetailPage } from './user-detail-page';

const superadmin: Me = { id: 's1', userName: 'root', displayName: 'Root', role: 'superadmin', principalType: 'user' };
const admin: Me = { id: 'a1', userName: 'ana', displayName: 'Ana', role: 'admin', principalType: 'user' };

const detail = (over: Partial<UserDetail> = {}): UserDetail => ({
  id: 'u1',
  userName: 'lucia',
  displayName: 'Lucía García',
  role: 'user',
  status: 'active',
  locked: false,
  lockoutEndsAt: null,
  createdAt: '2026-11-01T10:00:00Z',
  activatedAt: '2026-11-02T10:00:00Z',
  createdByUserId: 's1',
  activeDevices: 2,
  activeTokens: 3,
  ...over,
});

const ACTION_LABELS = [
  'Guardar el nombre',
  'Cambiar el rol',
  'Regenerar invitación',
  'Generar enlace de restablecimiento',
  'Desbloquear',
  'Desactivar',
  'Reactivar',
];

const GONE: [string, Me | null][] = [
  ['signs out', null],
  ['is replaced by another person', { id: 'x9', userName: 'eva', displayName: 'Eva', role: 'superadmin', principalType: 'user' }],
];

describe('UserDetailPage (/admin/users/:id)', () => {
  let backend: HttpTestingController;
  let dialogs: { showOneTimeLink: ReturnType<typeof vi.fn>; confirm: ReturnType<typeof vi.fn> };
  let user: ReturnType<typeof signal<Me | null>>;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    user = signal<Me | null>(superadmin);
    dialogs = { showOneTimeLink: vi.fn(async () => undefined), confirm: vi.fn(async () => true) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/users/:id', component: UserDetailPage },
          { path: '**', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user } },
        { provide: AppDialogs, useValue: dialogs },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  async function open(target: UserDetail) {
    harness = await RouterTestingHarness.create(`/admin/users/${target.id}`);
    backend.expectOne(`/api/admin/users/${target.id}`).flush(target);
    await settle(harness.fixture);
    flushSpaces();
  }

  /** The requests of the reassignment panel, shown to the superadmin on a deactivated account (issue 0163). */
  function flushSpaces() {
    backend.match((r) => r.url === '/api/spaces').forEach((r) => r.flush([]));
    backend.match((r) => r.url === '/api/admin/users').forEach((r) => r.flush([]));
  }

  const root = () => harness.routeNativeElement as HTMLElement;
  const buttons = () => Array.from(root().querySelectorAll('button')).map((b) => b.textContent?.trim());
  const button = (label: string) => Array.from(root().querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;
  const field = (name: string) => text(harness.fixture, `[data-testid="user-${name}"]`);

  it('links the superadmin to the audit of what an admin did to the users they created', async () => {
    await open(detail({ id: 'a9', role: 'admin' }));
    backend.match((r) => r.url.includes('/assignments')).forEach((r) => r.flush({ users: [], spaces: [], groups: [] }));
    const link = [...root().querySelectorAll('a')].find(
      (a) => a.textContent?.trim() === 'Acciones de este admin sobre usuarios que creó',
    );
    expect(link?.getAttribute('href')).toBe('/admin/audit?principalId=a9&targetCreatedBy=a9');
  });

  it('does not offer that shortcut to an admin nor on an account that is not an admin', async () => {
    await open(detail());
    expect(root().textContent).not.toContain('usuarios que creó');
  });

  it('shows the data, the counts of Devices and Tokens and the lock', async () => {
    await open(detail({ locked: true, lockoutEndsAt: '2026-12-01T12:00:00Z' }));
    expect(text(harness.fixture, 'h1')).toBe('Lucía García');
    expect(field('username')).toBe('lucia');
    expect(field('role')).toBe('Usuario');
    expect(field('status')).toBe('Activo');
    expect(field('devices')).toBe('2');
    expect(field('tokens')).toBe('3');
    expect(field('lock')).toContain('Bloqueado hasta');
  });

  it('links to the Devices and Tokens of the user (issue 0037)', async () => {
    await open(detail());
    expect(root().querySelector('a[href="/admin/users/u1/devices"]')?.textContent?.trim()).toBe('Ver sus Dispositivos');
    expect(root().querySelector('a[href="/admin/users/u1/tokens"]')?.textContent?.trim()).toBe('Ver sus Tokens');
  });

  it('shows the superadmin the assignments panel on an admin (issue 0095)', async () => {
    harness = await RouterTestingHarness.create('/admin/users/a2');
    backend.expectOne('/api/admin/users/a2').flush(detail({ id: 'a2', userName: 'marta', role: 'admin' }));
    await settle(harness.fixture);
    backend.expectOne('/api/admin/admins/a2/assignments').flush({ spaces: [], users: [] });
    backend.expectOne('/api/spaces').flush([]);
    backend.expectOne((r) => r.url === '/api/admin/users').flush([]);
    await settle(harness.fixture);
    expect(root().querySelector('app-admin-assignments-panel')).not.toBeNull();
    expect(root().querySelector('#assign-space-select')).not.toBeNull();
  });

  it('shows no assignments panel on a user', async () => {
    await open(detail());
    expect(root().querySelector('app-admin-assignments-panel')).toBeNull();
  });

  it('shows no assignments panel to an admin, even on another admin', async () => {
    user.set(admin);
    await open(detail({ id: 'a2', role: 'admin' }));
    expect(root().querySelector('app-admin-assignments-panel')).toBeNull();
  });

  it('shows an admin no action on another admin (Q19)', async () => {
    user.set(admin);
    await open(detail({ id: 'a2', role: 'admin', locked: true }));
    for (const label of ACTION_LABELS) expect(buttons()).not.toContain(label);
    expect(root().querySelector('#user-display-name')).toBeNull();
    expect(root().querySelector('#user-role')).toBeNull();
  });

  it('shows an admin the actions on a user, without the role change', async () => {
    user.set(admin);
    await open(detail());
    expect(buttons()).toEqual(expect.arrayContaining(['Guardar el nombre', 'Generar enlace de restablecimiento', 'Desactivar']));
    expect(buttons()).not.toContain('Cambiar el rol');
    expect(root().querySelector('#user-role')).toBeNull();
  });

  it('on a pending user offers only to regenerate the invitation, and shows no link', async () => {
    await open(detail({ status: 'pendingactivation', activatedAt: null }));
    expect(field('status')).toBe('Pendiente de activación');
    expect(buttons()).toContain('Regenerar invitación');
    expect(buttons()).not.toContain('Generar enlace de restablecimiento');
    expect(root().textContent).not.toContain('/invitation#');
  });

  it('regenerates the invitation and shows the new link once', async () => {
    await open(detail({ status: 'pendingactivation', activatedAt: null }));
    button('Regenerar invitación').click();
    backend
      .expectOne((r) => r.method === 'POST' && r.url === '/api/admin/users/u1/invitation')
      .flush({ invitationUrl: 'https://nas.local/invitation#nuevo', expiresAt: '2026-12-08T10:00:00Z' }, { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    expect(dialogs.showOneTimeLink).toHaveBeenCalledTimes(1);
    expect(dialogs.showOneTimeLink.mock.calls[0][0]).toMatchObject({ url: 'https://nas.local/invitation#nuevo' });
    expect(root().textContent).not.toContain('/invitation#nuevo');
  });

  it('generates a reset link and shows it once', async () => {
    await open(detail());
    button('Generar enlace de restablecimiento').click();
    backend
      .expectOne('/api/admin/users/u1/password-reset')
      .flush({ resetUrl: 'https://nas.local/invitation#reset', expiresAt: '2026-12-02T10:00:00Z' }, { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    expect(dialogs.showOneTimeLink.mock.calls[0][0]).toMatchObject({ url: 'https://nas.local/invitation#reset' });
  });

  it.each(GONE)('does not show a new invitation link that arrives once the person who asked %s', async (_how, next) => {
    await open(detail({ status: 'pendingactivation', activatedAt: null }));
    button('Regenerar invitación').click();
    const request = backend.expectOne((r) => r.method === 'POST' && r.url === '/api/admin/users/u1/invitation');
    user.set(next);
    request.flush({ invitationUrl: 'https://nas.local/invitation#nuevo', expiresAt: '2026-12-08T10:00:00Z' }, { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    expect(dialogs.showOneTimeLink).not.toHaveBeenCalled();
  });

  it.each(GONE)('does not show a reset link that arrives once the person who asked %s', async (_how, next) => {
    await open(detail());
    button('Generar enlace de restablecimiento').click();
    const request = backend.expectOne('/api/admin/users/u1/password-reset');
    user.set(next);
    request.flush({ resetUrl: 'https://nas.local/invitation#reset', expiresAt: '2026-12-02T10:00:00Z' }, { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    expect(dialogs.showOneTimeLink).not.toHaveBeenCalled();
  });

  it('deactivates after confirming and shows the account deactivated with 0 Devices and 0 Tokens', async () => {
    await open(detail());
    button('Desactivar').click();
    await settle(harness.fixture);
    expect(dialogs.confirm).toHaveBeenCalledTimes(1);
    backend.expectOne((r) => r.method === 'POST' && r.url === '/api/admin/users/u1/deactivate').flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u1').flush(detail({ status: 'deactivated', activeDevices: 0, activeTokens: 0 }));
    await settle(harness.fixture);
    flushSpaces();
    expect(field('status')).toBe('Desactivado');
    expect(field('devices')).toBe('0');
    expect(field('tokens')).toBe('0');
    expect(text(harness.fixture, '[role="status"]')).toBe('Usuario desactivado');
    expect(buttons()).toContain('Reactivar');
  });

  it('does nothing when the deactivation is not confirmed', async () => {
    dialogs.confirm.mockResolvedValueOnce(false);
    await open(detail());
    button('Desactivar').click();
    await settle(harness.fixture);
    expect(field('status')).toBe('Activo');
  });

  it('reactivates after confirming', async () => {
    await open(detail({ status: 'deactivated', activeDevices: 0, activeTokens: 0 }));
    button('Reactivar').click();
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u1/reactivate').flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u1').flush(detail());
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="status"]')).toBe('Usuario reactivado');
  });

  it('unlocks', async () => {
    await open(detail({ locked: true, lockoutEndsAt: '2026-12-01T12:00:00Z' }));
    button('Desbloquear').click();
    backend.expectOne('/api/admin/users/u1/unlock').flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u1').flush(detail());
    await settle(harness.fixture);
    expect(field('lock')).toBe('No');
  });

  it('edits the display name', async () => {
    await open(detail());
    type(harness.fixture, '#user-display-name', 'Lucía G.');
    submit(harness.fixture);
    const patch = backend.expectOne((r) => r.method === 'PATCH');
    expect(patch.request.body).toEqual({ displayName: 'Lucía G.' });
    patch.flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u1').flush(detail({ displayName: 'Lucía G.' }));
    await settle(harness.fixture);
    expect(text(harness.fixture, 'h1')).toBe('Lucía G.');
  });

  it('changes the role (superadmin only)', async () => {
    await open(detail());
    const role = root().querySelector<HTMLSelectElement>('#user-role')!;
    role.value = 'admin';
    role.dispatchEvent(new Event('change'));
    button('Cambiar el rol').click();
    const put = backend.expectOne((r) => r.method === 'PUT' && r.url === '/api/admin/users/u1/role');
    expect(put.request.body).toEqual({ role: 'admin' });
    put.flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u1').flush(detail({ role: 'admin' }));
    await settle(harness.fixture);
    // The account is now an admin, so the assignments panel appears and loads.
    backend.expectOne('/api/admin/admins/u1/assignments').flush({ spaces: [], users: [] });
    backend.expectOne('/api/spaces').flush([]);
    backend.expectOne((r) => r.url === '/api/admin/users').flush([]);
    await settle(harness.fixture);
    expect(field('role')).toBe('Administrador');
  });

  it('shows the message of last_superadmin and changes nothing', async () => {
    await open(detail({ id: 's2', role: 'superadmin' }));
    const role = root().querySelector<HTMLSelectElement>('#user-role')!;
    role.value = 'admin';
    role.dispatchEvent(new Event('change'));
    button('Cambiar el rol').click();
    backend.expectOne('/api/admin/users/s2/role').flush({ code: 'last_superadmin' }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('Debe quedar al menos un superadmin activo');
    expect(field('role')).toBe('Superadministrador');
  });

  it('shows the message of a 403 on an action', async () => {
    await open(detail());
    button('Desactivar').click();
    await settle(harness.fixture);
    backend.expectOne('/api/admin/users/u1/deactivate').flush({ code: 'user_not_manageable' }, { status: 403, statusText: 'Forbidden' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('No puedes gestionar esta cuenta');
    expect(field('status')).toBe('Activo');
  });

  it('on the own account offers neither the role change nor the deactivation', async () => {
    await open(detail({ id: 's1', userName: 'root', role: 'superadmin' }));
    expect(buttons()).not.toContain('Cambiar el rol');
    expect(buttons()).not.toContain('Desactivar');
  });

  it('shows the error when the user does not exist', async () => {
    harness = await RouterTestingHarness.create('/admin/users/nope');
    backend.expectOne('/api/admin/users/nope').flush({ code: 'user_not_found' }, { status: 404, statusText: 'Not Found' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('No existe o no tienes acceso');
  });
});

describe('UserDetailPage: Espacios of a deactivated user', () => {
  it.each([
    ['superadmin', superadmin, detail({ status: 'deactivated' }), true],
    ['superadmin on an active user', superadmin, detail(), false],
    ['admin', admin, detail({ status: 'deactivated' }), false],
  ])('offers the reassignment to the %s: %o', async (_, me, target, offered) => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'admin/users/:id', component: UserDetailPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: signal<Me | null>(me) } },
      ],
    });
    const backend = TestBed.inject(HttpTestingController);
    const harness = await RouterTestingHarness.create(`/admin/users/${target.id}`);
    backend.expectOne(`/api/admin/users/${target.id}`).flush(target);
    await settle(harness.fixture);
    expect(harness.routeNativeElement!.querySelector('app-reassign-spaces-panel') !== null).toBe(offered);
  });
});
