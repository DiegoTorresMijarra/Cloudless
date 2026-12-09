import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AdminAssignments } from '../../../shared/api/assignment-api';
import { settle, text } from '../../form-testing';
import { AdminAssignmentsPanel } from './admin-assignments-panel';

const empty: AdminAssignments = { spaces: [], users: [] };

const activeUsers = [
  { id: 'id-pablo', userName: 'pablo', displayName: 'Pablo', role: 'user', status: 'active' },
  { id: 'id-lucia', userName: 'lucia', displayName: 'Lucía', role: 'user', status: 'active' },
];

const spaces = [
  { id: 'sp-lucia', name: 'Lucía', state: 'active' },
  { id: 'sp-pablo', name: 'Pablo', state: 'active' },
];

describe('AdminAssignmentsPanel (issue 0095)', () => {
  let backend: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  /** Superadmin mode (adminId given): reads the assignments of that admin and the options to assign. */
  async function openFor(assignments: AdminAssignments) {
    const fixture = TestBed.createComponent(AdminAssignmentsPanel);
    fixture.componentRef.setInput('adminId', 'a1');
    fixture.detectChanges();
    backend.expectOne('/api/admin/admins/a1/assignments').flush(assignments);
    backend.expectOne('/api/spaces').flush(spaces);
    backend.expectOne((r) => r.url === '/api/admin/users').flush(activeUsers);
    await settle(fixture);
    return fixture;
  }

  const root = (f: { nativeElement: unknown }) => f.nativeElement as HTMLElement;
  const rows = (f: { nativeElement: unknown }, kind: string) => Array.from(root(f).querySelectorAll(`[data-testid="${kind}"]`));
  const options = (f: { nativeElement: unknown }, id: string) =>
    Array.from(root(f).querySelectorAll<HTMLOptionElement>(`#${id} option`)).map((o) => o.textContent?.trim());

  it('lists Espacios and users with their origin, and offers only what is not assigned yet', async () => {
    const fixture = await openFor({
      spaces: [{ spaceId: 'sp-pablo', name: 'Pablo', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
      users: [{ userId: 'id-pablo', userName: 'pablo', origin: 'created_by_admin', assignedAt: '2026-12-01T10:00:00Z' }],
    });
    expect(rows(fixture, 'assigned-space')).toHaveLength(1);
    expect(rows(fixture, 'assigned-space')[0].textContent).toContain('Manual');
    expect(rows(fixture, 'assigned-user')[0].textContent).toContain('pablo');
    expect(options(fixture, 'assign-space-select')).toEqual(['Elige un Espacio', 'Lucía']);
    expect(options(fixture, 'assign-user-select')).toEqual(['Elige un usuario', 'lucia']);
  });

  it('assigns the chosen Espacio and shows it with origin manual (Gherkin 2)', async () => {
    const fixture = await openFor(empty);
    const select = root(fixture).querySelector<HTMLSelectElement>('#assign-space-select')!;
    select.value = 'sp-lucia';
    select.dispatchEvent(new Event('change'));
    root(fixture).querySelector('form[aria-label="Asignar un Espacio"]')!.dispatchEvent(new Event('submit'));
    const put = backend.expectOne('/api/admin/admins/a1/assignments/spaces/sp-lucia');
    expect(put.request.method).toBe('PUT');
    put.flush(null);
    await settle(fixture);
    backend
      .expectOne('/api/admin/admins/a1/assignments')
      .flush({ spaces: [{ spaceId: 'sp-lucia', name: 'Lucía', origin: 'manual', assignedAt: '2026-12-02T10:00:00Z' }], users: [] });
    await settle(fixture);
    expect(rows(fixture, 'assigned-space')[0].textContent).toContain('Lucía');
    expect(rows(fixture, 'assigned-space')[0].textContent).toContain('Manual');
  });

  it('assigns a user', async () => {
    const fixture = await openFor(empty);
    const select = root(fixture).querySelector<HTMLSelectElement>('#assign-user-select')!;
    select.value = 'id-pablo';
    select.dispatchEvent(new Event('change'));
    root(fixture).querySelector('form[aria-label="Asignar un usuario"]')!.dispatchEvent(new Event('submit'));
    const put = backend.expectOne('/api/admin/admins/a1/assignments/users/id-pablo');
    expect(put.request.method).toBe('PUT');
    put.flush(null);
    await settle(fixture);
    backend.expectOne('/api/admin/admins/a1/assignments').flush(empty);
  });

  it('shows owner_assigned Espacios apart, with the owner and no remove button (Q53)', async () => {
    const fixture = await openFor({
      spaces: [{ spaceId: 'sp-lucia', name: 'Lucía', origin: 'owner_assigned', viaUserId: 'id-lucia' }],
      users: [{ userId: 'id-lucia', userName: 'lucia', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
    });
    expect(rows(fixture, 'assigned-space')).toHaveLength(0);
    const derived = rows(fixture, 'owner-assigned-space');
    expect(derived).toHaveLength(1);
    expect(derived[0].textContent).toContain('a través de lucia');
    expect(derived[0].querySelector('button')).toBeNull();
  });

  it('removes an Espacio', async () => {
    const fixture = await openFor({
      spaces: [{ spaceId: 'sp-pablo', name: 'Pablo', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
      users: [],
    });
    const remove = rows(fixture, 'assigned-space')[0].querySelector('button')!;
    expect(remove.getAttribute('aria-label')).toBe('Quitar el Espacio Pablo');
    remove.click();
    const del = backend.expectOne('/api/admin/admins/a1/assignments/spaces/sp-pablo');
    expect(del.request.method).toBe('DELETE');
    del.flush(null);
    await settle(fixture);
    backend.expectOne('/api/admin/admins/a1/assignments').flush(empty);
  });

  it('keeps the assignment and names the owner on 409 space_reachable_via_user (Gherkin 6)', async () => {
    const fixture = await openFor({
      spaces: [{ spaceId: 'sp-lucia', name: 'Lucía', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
      users: [{ userId: 'id-lucia', userName: 'lucia', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
    });
    rows(fixture, 'assigned-space')[0].querySelector('button')!.click();
    backend
      .expectOne('/api/admin/admins/a1/assignments/spaces/sp-lucia')
      .flush(
        { type: 'about:blank', title: 'Conflict', status: 409, code: 'space_reachable_via_user', viaUserId: 'id-lucia' },
        { status: 409, statusText: 'Conflict' },
      );
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBe(
      'Este admin sigue llegando a este Espacio porque tiene asignado a su propietario, lucia. Quita primero esa asignación',
    );
    expect(rows(fixture, 'assigned-space')).toHaveLength(1);
  });

  it('shows the message of the code when assigning fails (not_an_admin)', async () => {
    const fixture = await openFor(empty);
    const select = root(fixture).querySelector<HTMLSelectElement>('#assign-user-select')!;
    select.value = 'id-pablo';
    select.dispatchEvent(new Event('change'));
    root(fixture).querySelector('form[aria-label="Asignar un usuario"]')!.dispatchEvent(new Event('submit'));
    backend
      .expectOne('/api/admin/admins/a1/assignments/users/id-pablo')
      .flush({ type: 'about:blank', title: 'Conflict', status: 409, code: 'not_an_admin' }, { status: 409, statusText: 'Conflict' });
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBeTruthy();
  });

  it('is read-only without adminId: reads /api/me/assignments and shows no forms or buttons', async () => {
    const fixture = TestBed.createComponent(AdminAssignmentsPanel);
    fixture.componentRef.setInput('adminId', null);
    fixture.detectChanges();
    backend.expectOne('/api/me/assignments').flush({
      spaces: [{ spaceId: 'sp-pablo', name: 'Pablo', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
      users: [{ userId: 'id-pablo', userName: 'pablo', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
    });
    await settle(fixture);
    expect(rows(fixture, 'assigned-space')).toHaveLength(1);
    expect(root(fixture).querySelector('form')).toBeNull();
    expect(root(fixture).querySelector('button')).toBeNull();
  });
});
