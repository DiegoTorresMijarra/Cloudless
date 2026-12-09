import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AssignmentApi } from './assignment-api';

describe('AssignmentApi (authorization.md section 10.3)', () => {
  let api: AssignmentApi;
  let backend: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    api = TestBed.inject(AssignmentApi);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  it('reads the assignments of an admin and the own ones', () => {
    api.listFor('a 1').subscribe();
    expect(backend.expectOne('/api/admin/admins/a%201/assignments').request.method).toBe('GET');
    api.mine().subscribe();
    expect(backend.expectOne('/api/me/assignments').request.method).toBe('GET');
  });

  it('assigns and removes Espacios and users with PUT and DELETE', () => {
    const base = '/api/admin/admins/a1/assignments';
    api.assignSpace('a1', 's1').subscribe();
    expect(backend.expectOne(`${base}/spaces/s1`).request.method).toBe('PUT');
    api.unassignSpace('a1', 's1').subscribe();
    expect(backend.expectOne(`${base}/spaces/s1`).request.method).toBe('DELETE');
    api.assignUser('a1', 'u1').subscribe();
    expect(backend.expectOne(`${base}/users/u1`).request.method).toBe('PUT');
    api.unassignUser('a1', 'u1').subscribe();
    expect(backend.expectOne(`${base}/users/u1`).request.method).toBe('DELETE');
  });

  it('lists the Espacios to choose from, keeping only id and name', () => {
    let result: unknown;
    api.listSpaces().subscribe((r) => (result = r));
    backend.expectOne('/api/spaces').flush([{ id: 's1', name: 'Lucía', ownerUserId: 'u', state: 'Active' }]);
    expect(result).toEqual([{ id: 's1', name: 'Lucía' }]);
  });
});
