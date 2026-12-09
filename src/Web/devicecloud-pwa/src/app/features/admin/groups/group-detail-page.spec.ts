import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../../core/auth/auth.service';
import { AdminAssignments } from '../../../shared/api/assignment-api';
import { GroupDetail } from '../../../shared/api/group-api';
import { Me } from '../../../shared/api/identity-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { settle, text } from '../../form-testing';
import { GroupDetailPage } from './group-detail-page';

const superadmin: Me = { id: 's1', userName: 'root', displayName: 'Root', role: 'superadmin', principalType: 'user' };
const marta: Me = { id: 'a1', userName: 'marta', displayName: 'Marta', role: 'admin', principalType: 'user' };

const group = (members: string[] = [], over: Partial<GroupDetail> = {}): GroupDetail => ({
  id: 'g1',
  name: 'Familia',
  managedByAdminUserId: null,
  members: members.map((userName) => ({ userId: `id-${userName}`, userName, displayName: userName.toUpperCase() })),
  ...over,
});

const activeUsers = [
  { id: 'id-pablo', userName: 'pablo', displayName: 'Pablo', role: 'user', status: 'active' },
  { id: 'id-lucia', userName: 'lucia', displayName: 'Lucía', role: 'user', status: 'active' },
  { id: 'id-marta', userName: 'marta', displayName: 'Marta', role: 'user', status: 'active' },
];

const assigned = (...names: string[]): AdminAssignments => ({
  spaces: [],
  users: names.map((userName) => ({ userId: `id-${userName}`, userName, origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' })),
});

describe('GroupDetailPage (/admin/groups/:id, issue 0095)', () => {
  let backend: HttpTestingController;
  let dialogs: { confirm: ReturnType<typeof vi.fn> };
  let user: ReturnType<typeof signal<Me | null>>;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    user = signal<Me | null>(superadmin);
    dialogs = { confirm: vi.fn(async () => true) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/groups/:id', component: GroupDetailPage },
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

  const root = () => harness.routeNativeElement as HTMLElement;
  const members = () => Array.from(root().querySelectorAll('[data-testid="group-member"]'));
  const options = () => Array.from(root().querySelectorAll<HTMLOptionElement>('#group-member-select option')).map((o) => o.textContent?.trim());
  const button = (label: string) => Array.from(root().querySelectorAll('button')).find((b) => b.textContent?.trim() === label);
  const submitForm = (label: string) => root().querySelector(`form[aria-label="${label}"]`)!.dispatchEvent(new Event('submit'));

  /** Opens the group; the selector's candidates come from the users list (superadmin) or from the own assignments (admin). */
  async function open(detail: GroupDetail, candidates?: AdminAssignments) {
    harness = await RouterTestingHarness.create('/admin/groups/g1');
    backend.expectOne('/api/admin/groups/g1').flush(detail);
    if (user()?.role === 'superadmin') {
      const request = backend.expectOne((r) => r.url === '/api/admin/users');
      expect(request.request.params.get('role')).toBe('user');
      expect(request.request.params.get('status')).toBe('active');
      request.flush(activeUsers);
    } else {
      backend.expectOne('/api/me/assignments').flush(candidates ?? assigned());
    }
    await settle(harness.fixture);
  }

  it('shows the name and the members, each with a remove button', async () => {
    await open(group(['pablo', 'lucia']));
    expect(text(harness.fixture, 'h1')).toBe('Familia');
    expect(members().map((m) => m.textContent)).toEqual([expect.stringContaining('pablo'), expect.stringContaining('lucia')]);
    expect(members()[0].querySelector('button')?.getAttribute('aria-label')).toBe('Quitar a pablo del grupo');
  });

  it('offers the superadmin the active users that are not members, and never themselves', async () => {
    user.set({ ...superadmin, id: 'id-marta', userName: 'marta' });
    await open(group(['pablo']));
    expect(options()).toEqual(['Elige un usuario', 'lucia']);
  });

  it('offers an admin only their assigned users (Gherkin: Marta sees only pablo)', async () => {
    user.set(marta);
    await open(group([], { managedByAdminUserId: 'a1' }), assigned('pablo'));
    expect(options()).toEqual(['Elige un usuario', 'pablo']);
  });

  it('adds the chosen user and shows one member (Gherkin: the superadmin adds pablo)', async () => {
    await open(group());
    const select = root().querySelector<HTMLSelectElement>('#group-member-select')!;
    select.value = 'id-pablo';
    select.dispatchEvent(new Event('change'));
    submitForm('Añadir miembro');
    const put = backend.expectOne('/api/admin/groups/g1/members/id-pablo');
    expect(put.request.method).toBe('PUT');
    put.flush(null);
    await settle(harness.fixture);
    backend.expectOne('/api/admin/groups/g1').flush(group(['pablo']));
    await settle(harness.fixture);
    expect(members()).toHaveLength(1);
    expect(text(harness.fixture, '[role="status"]')).toContain('Miembro añadido');
  });

  it('shows cannot_add_self when the server refuses and keeps the members', async () => {
    await open(group(['pablo']));
    const select = root().querySelector<HTMLSelectElement>('#group-member-select')!;
    select.value = 'id-lucia';
    select.dispatchEvent(new Event('change'));
    submitForm('Añadir miembro');
    backend.expectOne('/api/admin/groups/g1/members/id-lucia').flush({ code: 'cannot_add_self' }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('No puedes añadirte a ti mismo a un grupo');
    expect(members()).toHaveLength(1);
  });

  it('does not call the server without choosing a user', async () => {
    await open(group());
    submitForm('Añadir miembro');
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('Elige un usuario');
  });

  it('removes a member', async () => {
    await open(group(['pablo', 'lucia']));
    (members()[0].querySelector('button') as HTMLButtonElement).click();
    const del = backend.expectOne('/api/admin/groups/g1/members/id-pablo');
    expect(del.request.method).toBe('DELETE');
    del.flush(null);
    await settle(harness.fixture);
    backend.expectOne('/api/admin/groups/g1').flush(group(['lucia']));
    await settle(harness.fixture);
    expect(members()).toHaveLength(1);
  });

  it('offers no remove button on the own membership (Q68)', async () => {
    user.set({ ...superadmin, id: 'id-pablo', userName: 'pablo' });
    await open(group(['pablo', 'lucia']));
    expect(members()[0].querySelector('button')).toBeNull();
    expect(members()[1].querySelector('button')).not.toBeNull();
  });

  it('shows user_not_manageable on a member the admin may not touch', async () => {
    await open(group(['pablo']));
    (members()[0].querySelector('button') as HTMLButtonElement).click();
    backend.expectOne('/api/admin/groups/g1/members/id-pablo').flush({ code: 'user_not_manageable' }, { status: 403, statusText: 'Forbidden' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('No puedes gestionar esta cuenta');
  });

  it('renames the group', async () => {
    await open(group());
    const input = root().querySelector<HTMLInputElement>('#group-rename')!;
    input.value = ' Familia cercana ';
    input.dispatchEvent(new Event('input'));
    submitForm('Renombrar el grupo');
    const patch = backend.expectOne('/api/admin/groups/g1');
    expect(patch.request.method).toBe('PATCH');
    expect(patch.request.body).toEqual({ name: 'Familia cercana' });
    patch.flush(null);
    await settle(harness.fixture);
    backend.expectOne('/api/admin/groups/g1').flush(group([], { name: 'Familia cercana' }));
    await settle(harness.fixture);
    expect(text(harness.fixture, 'h1')).toBe('Familia cercana');
  });

  it('shows group_name_taken on a rename', async () => {
    await open(group());
    const input = root().querySelector<HTMLInputElement>('#group-rename')!;
    input.value = 'Amigos';
    input.dispatchEvent(new Event('input'));
    submitForm('Renombrar el grupo');
    backend.expectOne('/api/admin/groups/g1').flush({ code: 'group_name_taken' }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('Ya existe un grupo con ese nombre');
  });

  it('shows group_not_manageable when the group is not the admin\'s', async () => {
    user.set(marta);
    harness = await RouterTestingHarness.create('/admin/groups/g1');
    backend.expectOne('/api/admin/groups/g1').flush({ code: 'group_not_manageable' }, { status: 403, statusText: 'Forbidden' });
    backend.expectOne('/api/me/assignments').flush(assigned());
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('No puedes gestionar este grupo');
    expect(root().querySelector('h1')).toBeNull();
  });

  it('deletes a group without ACEs after one confirmation', async () => {
    await open(group());
    button('Eliminar grupo')!.click();
    await settle(harness.fixture);
    expect(dialogs.confirm).toHaveBeenCalledTimes(1);
    const del = backend.expectOne('/api/admin/groups/g1');
    expect(del.request.method).toBe('DELETE');
    expect(del.request.body).toBeNull();
    del.flush(null);
    await settle(harness.fixture);
    expect(TestBed.inject(Router).url).toBe('/admin/groups');
  });

  it('asks again with the ACE count on confirmation_required and deletes with confirm only if accepted (Gherkin)', async () => {
    await open(group(['pablo']));
    button('Eliminar grupo')!.click();
    await settle(harness.fixture);
    backend.expectOne('/api/admin/groups/g1').flush({ code: 'confirmation_required', aceCount: 3 }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(dialogs.confirm).toHaveBeenCalledTimes(2);
    expect(dialogs.confirm.mock.calls[1][0].message).toContain('3 permisos');
    const confirmed = backend.expectOne('/api/admin/groups/g1');
    expect(confirmed.request.method).toBe('DELETE');
    expect(confirmed.request.body).toEqual({ confirm: true });
    confirmed.flush(null);
    await settle(harness.fixture);
    expect(TestBed.inject(Router).url).toBe('/admin/groups');
  });

  it('deletes nothing when the ACE confirmation is declined', async () => {
    await open(group(['pablo']));
    dialogs.confirm.mockResolvedValueOnce(true).mockResolvedValueOnce(false);
    button('Eliminar grupo')!.click();
    await settle(harness.fixture);
    backend.expectOne('/api/admin/groups/g1').flush({ code: 'confirmation_required', aceCount: 1 }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(dialogs.confirm.mock.calls[1][0].message).toContain('1 permiso');
    expect(dialogs.confirm.mock.calls[1][0].message).not.toContain('1 permisos');
    backend.expectNone('/api/admin/groups/g1');
    expect(TestBed.inject(Router).url).toBe('/admin/groups/g1');
  });

  it('does not delete when the first confirmation is declined', async () => {
    await open(group());
    dialogs.confirm.mockResolvedValueOnce(false);
    button('Eliminar grupo')!.click();
    await settle(harness.fixture);
    backend.expectNone('/api/admin/groups/g1');
  });
});
