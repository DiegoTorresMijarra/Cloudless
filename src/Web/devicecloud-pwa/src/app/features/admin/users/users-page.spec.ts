import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { UserSummary } from '../../../shared/api/user-admin-api';
import { settle, submit, text, type } from '../../form-testing';
import { UsersPage } from './users-page';

const users: UserSummary[] = [
  { id: 'u1', userName: 'lucia', displayName: 'Lucía García', role: 'user', status: 'pendingactivation' },
  { id: 'u2', userName: 'marta', displayName: 'Marta Ruiz', role: 'admin', status: 'active', locked: true },
  { id: 'u3', userName: 'pablo', displayName: 'Pablo Gil', role: 'user', status: 'deactivated' },
];

describe('UsersPage (/admin/users)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/users', component: UsersPage },
          { path: '**', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create('/admin/users');
    backend.expectOne((r) => r.url === '/api/admin/users').flush(users);
    await settle(harness.fixture);
  });

  afterEach(() => backend.verify());

  const root = () => harness.routeNativeElement as HTMLElement;
  const rows = () => Array.from(root().querySelectorAll('[data-testid="user-row"]'));

  it('lists the users with role, status and lock', () => {
    expect(root().querySelector('h1')?.textContent?.trim()).toBe('Usuarios');
    expect(rows().length).toBe(3);
    expect(rows()[0].textContent).toContain('Lucía García');
    expect(rows()[0].textContent).toContain('lucia');
    expect(rows()[0].textContent).toContain('Usuario');
    expect(rows()[0].textContent).toContain('Pendiente de activación');
    expect(rows()[0].textContent).not.toContain('Bloqueado');
    expect(rows()[1].textContent).toContain('Administrador');
    expect(rows()[1].textContent).toContain('Bloqueado');
    expect(rows()[2].textContent).toContain('Desactivado');
  });

  it('links each user to its detail and offers the creation', () => {
    expect(rows()[0].querySelector('a')?.getAttribute('href')).toBe('/admin/users/u1');
    const create = Array.from(root().querySelectorAll('a')).find((a) => a.textContent?.trim() === 'Nuevo usuario');
    expect(create?.getAttribute('href')).toBe('/admin/users/new');
  });

  it('filters by role, status and text', async () => {
    const role = root().querySelector<HTMLSelectElement>('#users-filter-role')!;
    role.value = 'admin';
    role.dispatchEvent(new Event('change'));
    const status = root().querySelector<HTMLSelectElement>('#users-filter-status')!;
    status.value = 'active';
    status.dispatchEvent(new Event('change'));
    type(harness.fixture, '#users-filter-q', 'mar');
    submit(harness.fixture);
    const request = backend.expectOne((r) => r.url === '/api/admin/users');
    expect(request.request.params.get('role')).toBe('admin');
    expect(request.request.params.get('status')).toBe('active');
    expect(request.request.params.get('q')).toBe('mar');
    request.flush([users[1]]);
    await settle(harness.fixture);
    expect(rows().length).toBe(1);
  });

  it('ignores the answer of an older search that arrives late', async () => {
    type(harness.fixture, '#users-filter-q', 'mar');
    submit(harness.fixture);
    type(harness.fixture, '#users-filter-q', 'pab');
    submit(harness.fixture);
    const [older, newer] = backend.match((r) => r.url === '/api/admin/users');
    expect(newer.request.params.get('q')).toBe('pab');
    newer.flush([users[2]]);
    await settle(harness.fixture);
    older.flush([users[1]]);
    await settle(harness.fixture);
    expect(rows().length).toBe(1);
    expect(rows()[0].textContent).toContain('Pablo Gil');
  });

  it('says so when no user matches', async () => {
    submit(harness.fixture);
    backend.expectOne((r) => r.url === '/api/admin/users').flush([]);
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid="users-empty"]')).toBe('No hay usuarios que coincidan con el filtro.');
  });

  it('shows the error of the list', async () => {
    submit(harness.fixture);
    backend
      .expectOne((r) => r.url === '/api/admin/users')
      .flush({ code: 'insufficient_role' }, { status: 403, statusText: 'Forbidden' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('No tienes permiso para hacer esto');
  });
});
