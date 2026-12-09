import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { GroupApi } from './group-api';

describe('GroupApi (authorization.md section 10.2)', () => {
  let api: GroupApi;
  let backend: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    api = TestBed.inject(GroupApi);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  it('lists with the text and the cursor, leaving out the empty ones', () => {
    api.list('  ', null).subscribe();
    const first = backend.expectOne((r) => r.url === '/api/admin/groups');
    expect(first.request.method).toBe('GET');
    expect(first.request.params.keys()).toEqual([]);
    first.flush({ items: [], nextCursor: null });

    api.list(' fam ', 'c1').subscribe();
    const second = backend.expectOne((r) => r.url === '/api/admin/groups');
    expect(second.request.params.get('q')).toBe('fam');
    expect(second.request.params.get('cursor')).toBe('c1');
    second.flush({ items: [], nextCursor: null });
  });

  it('creates with the name and, if given, the managing admin', () => {
    api.create('Familia').subscribe();
    const plain = backend.expectOne('/api/admin/groups');
    expect(plain.request.method).toBe('POST');
    expect(plain.request.body).toEqual({ name: 'Familia' });
    plain.flush({});

    api.create('Familia', 'a1').subscribe();
    const managed = backend.expectOne('/api/admin/groups');
    expect(managed.request.body).toEqual({ name: 'Familia', managedByAdminUserId: 'a1' });
    managed.flush({});
  });

  it('uses the routes and bodies of the rest of the operations', () => {
    api.get('g 1').subscribe();
    const get = backend.expectOne('/api/admin/groups/g%201');
    expect(get.request.method).toBe('GET');
    api.rename('g1', 'Nuevo').subscribe();
    const rename = backend.expectOne('/api/admin/groups/g1');
    expect(rename.request.method).toBe('PATCH');
    expect(rename.request.body).toEqual({ name: 'Nuevo' });
    api.addMember('g1', 'u1').subscribe();
    const add = backend.expectOne((r) => r.method === 'PUT');
    expect(add.request.url).toBe('/api/admin/groups/g1/members/u1');
    api.removeMember('g1', 'u1').subscribe();
    const remove = backend.expectOne((r) => r.method === 'DELETE');
    expect(remove.request.url).toBe('/api/admin/groups/g1/members/u1');
  });

  it('deletes without a body, and with confirm only when asked to', () => {
    api.delete('g1').subscribe();
    const plain = backend.expectOne('/api/admin/groups/g1');
    expect(plain.request.method).toBe('DELETE');
    expect(plain.request.body).toBeNull();
    plain.flush(null);

    api.delete('g1', true).subscribe();
    const confirmed = backend.expectOne('/api/admin/groups/g1');
    expect(confirmed.request.method).toBe('DELETE');
    expect(confirmed.request.body).toEqual({ confirm: true });
    confirmed.flush(null);
  });
});
