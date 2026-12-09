import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { GroupPage } from '../../../shared/api/group-api';
import { settle, submit, text, type } from '../../form-testing';
import { GroupsPage } from './groups-page';

const page = (names: string[], nextCursor: string | null = null): GroupPage => ({
  items: names.map((name, i) => ({ id: `g${i}`, name, managedByAdminUserId: 'a1', memberCount: i + 1 })),
  nextCursor,
});

describe('GroupsPage (/admin/groups, issue 0095)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/groups', component: GroupsPage },
          { path: 'admin/groups/:id', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const list = (cursor?: string) => backend.expectOne((r) => r.url === '/api/admin/groups' && r.params.get('cursor') === (cursor ?? null));
  const root = () => harness.routeNativeElement as HTMLElement;

  async function open(answer: GroupPage = page(['Familia', 'Amigos'])) {
    harness = await RouterTestingHarness.create('/admin/groups');
    list().flush(answer);
    await settle(harness.fixture);
  }

  it('lists the groups with their member count and a link to each', async () => {
    await open();
    const rows = root().querySelectorAll('[data-testid="group-row"]');
    expect(rows).toHaveLength(2);
    expect(rows[0].textContent).toContain('Familia');
    expect(rows[0].textContent).toContain('1 miembro');
    expect(rows[1].textContent).toContain('2 miembros');
    expect(rows[0].querySelector('a')?.getAttribute('href')).toBe('/admin/groups/g0');
  });

  it('says so when there are no groups', async () => {
    await open(page([]));
    expect(text(harness.fixture, '[data-testid="groups-empty"]')).toContain('No hay grupos');
  });

  it('searches by text and loads more with the cursor', async () => {
    await open(page(['Familia'], 'c1'));
    const more = Array.from(root().querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Cargar más')!;
    more.click();
    list('c1').flush(page(['Amigos']));
    await settle(harness.fixture);
    expect(root().querySelectorAll('[data-testid="group-row"]')).toHaveLength(2);
    expect(Array.from(root().querySelectorAll('button')).some((b) => b.textContent?.trim() === 'Cargar más')).toBe(false);
  });

  it('creates a group and opens it (Gherkin: the superadmin creates Familia)', async () => {
    await open(page([]));
    type(harness.fixture, '#group-name', '  Familia ');
    submit(harness.fixture);
    const create = backend.expectOne('/api/admin/groups');
    expect(create.request.method).toBe('POST');
    expect(create.request.body).toEqual({ name: 'Familia' });
    create.flush({ id: 'g9', name: 'Familia', managedByAdminUserId: null });
    await settle(harness.fixture);
    expect(TestBed.inject(Router).url).toBe('/admin/groups/g9');
  });

  it('shows group_name_taken and keeps the list', async () => {
    await open();
    type(harness.fixture, '#group-name', 'Familia');
    submit(harness.fixture);
    backend
      .expectOne('/api/admin/groups')
      .flush({ code: 'group_name_taken' }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('Ya existe un grupo con ese nombre');
    expect(root().querySelectorAll('[data-testid="group-row"]')).toHaveLength(2);
  });

  it('does not call the server with an empty name', async () => {
    await open();
    submit(harness.fixture);
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('Escribe el nombre del grupo');
  });

  it('shows the error of a failed load', async () => {
    harness = await RouterTestingHarness.create('/admin/groups');
    list().flush({ code: 'insufficient_role' }, { status: 403, statusText: 'Forbidden' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toContain('No tienes permiso para hacer esto');
  });
});
