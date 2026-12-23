import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../../core/auth/auth.service';
import { Me } from '../../../shared/api/identity-api';
import { SpaceDetail } from '../../../shared/api/space-api';
import { settle, submit, type } from '../../form-testing';
import { marta, root, space, users } from './space-testing';
import { SpacesPage } from './spaces-page';

describe('SpacesPage (/admin/spaces)', () => {
  let backend: HttpTestingController;
  let harness: RouterTestingHarness;
  const user = signal<Me | null>(root);

  async function open(me: Me = root, spaces: SpaceDetail[] = [space()], listed = users) {
    user.set(me);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/spaces', component: SpacesPage },
          { path: '**', children: [] },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create('/admin/spaces');
    backend.expectOne('/api/admin/users').flush(listed);
    backend.expectOne('/api/spaces').flush(spaces);
    await settle(harness.fixture);
  }

  afterEach(() => backend.verify());

  const page = () => harness.routeNativeElement as HTMLElement;
  const rows = () => Array.from(page().querySelectorAll('[data-testid="space-row"]'));
  const options = (id: string) => Array.from(page().querySelectorAll(`${id} option`)).map((o) => o.textContent?.trim());
  const choose = (id: string, value: string) => {
    const select = page().querySelector<HTMLSelectElement>(id)!;
    select.value = value;
    select.dispatchEvent(new Event('change'));
  };

  it('lists usage, quota, owner, kind and the deactivated-owner mark, with a link to each Space', async () => {
    await open(root, [
      space(),
      space({ id: 'sp2', name: 'Ana', kind: 'personal', ownerUserId: 'u3', ownerInactiveSince: '2026-12-01T00:00:00Z', usage: { usedBytes: 1536, quotaBytes: null, percent: null, reservedBytes: 0 } }),
    ]);
    expect(rows().length).toBe(2);
    expect(rows()[0].querySelector('a')?.getAttribute('href')).toBe('/admin/spaces/sp1');
    for (const text of ['Fotos familia', 'Lucía García', 'Compartido', '0 B de 50 GB']) expect(rows()[0].textContent).toContain(text);
    expect(rows()[0].textContent).not.toContain('Propietario desactivado');
    for (const text of ['Ana Sanz', 'Personal', '1,5 KB', 'sin límite', 'Propietario desactivado']) expect(rows()[1].textContent).toContain(text);
  });

  it('asks the server for the Spaces of one owner', async () => {
    await open();
    choose('#spaces-filter-owner', 'u2');
    backend.expectOne('/api/spaces?ownerUserId=u2').flush([]);
    await settle(harness.fixture);
    expect(rows().length).toBe(0);
    expect(page().textContent).toContain('No hay Espacios');
  });

  it('creates a shared Space with its owner and the quota in exact bytes', async () => {
    await open();
    expect(options('#space-owner')).toEqual(['Elige una persona', 'Lucía García (lucia)', 'Pablo Gil (pablo)', 'Root (root)']);
    type(harness.fixture, '#space-name', ' Fotos verano ');
    choose('#space-owner', 'u1');
    type(harness.fixture, '#space-quota', '50');
    submit(harness.fixture);
    const request = backend.expectOne((r) => r.method === 'POST' && r.url === '/api/spaces');
    expect(request.request.body).toEqual({ name: 'Fotos verano', ownerUserId: 'u1', quotaBytes: 53_687_091_200 });
    request.flush(space({ id: 'sp9', name: 'Fotos verano' }), { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    backend.expectOne('/api/spaces').flush([space(), space({ id: 'sp9', name: 'Fotos verano' })]);
    await settle(harness.fixture);
    expect(rows().length).toBe(2);
    expect(page().querySelector('[role="status"]')?.textContent).toContain('Espacio «Fotos verano» creado');
  });

  it('sends nothing without a name, an owner or a readable quota', async () => {
    await open();
    submit(harness.fixture);
    await settle(harness.fixture);
    expect(page().querySelector('[role="alert"]')?.textContent).toContain('Escribe el nombre');
    type(harness.fixture, '#space-name', 'X');
    choose('#space-owner', 'u1');
    type(harness.fixture, '#space-quota', 'mucho');
    submit(harness.fixture);
    await settle(harness.fixture);
    expect(page().querySelector('[role="alert"]')?.textContent).toContain('La cuota no es válida');
  });

  it('shows the message of the code and keeps what was typed', async () => {
    await open();
    type(harness.fixture, '#space-name', 'Fotos familia');
    choose('#space-owner', 'u1');
    submit(harness.fixture);
    backend.expectOne((r) => r.method === 'POST').flush({ code: 'space_name_taken' }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(page().querySelector('[role="alert"]')?.textContent).toContain('Ya existe un Espacio con ese nombre');
    expect(page().querySelector<HTMLInputElement>('#space-name')?.value).toBe('Fotos familia');
  });

  it('shows an admin what the API returns and lets them pick themselves or an assigned user', async () => {
    await open(marta, [space({ name: 'Viajes Pablo', ownerUserId: 'u2' })], [users[1]]);
    expect(rows().length).toBe(1);
    expect(options('#space-owner')).toEqual(['Elige una persona', 'Marta Ruiz (marta)', 'Pablo Gil (pablo)']);
  });
});
