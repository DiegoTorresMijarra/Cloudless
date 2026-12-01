import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { UserAdminApi } from './user-admin-api';

describe('UserAdminApi (identity.md section 10.4)', () => {
  let api: UserAdminApi;
  let backend: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    api = TestBed.inject(UserAdminApi);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  it('lists with the role, status and text filters, leaving out the empty ones', async () => {
    const all = firstValueFrom(api.list({ role: '', status: '', q: '  ' }));
    const request = backend.expectOne((r) => r.url === '/api/admin/users');
    expect(request.request.method).toBe('GET');
    expect(request.request.params.keys()).toEqual([]);
    request.flush([]);
    await all;

    const filtered = firstValueFrom(api.list({ role: 'admin', status: 'pendingactivation', q: ' luc ' }));
    const second = backend.expectOne((r) => r.url === '/api/admin/users');
    expect(second.request.params.get('role')).toBe('admin');
    expect(second.request.params.get('status')).toBe('pendingactivation');
    expect(second.request.params.get('q')).toBe('luc');
    second.flush([]);
    await filtered;
  });

  it('uses the routes and bodies of each operation', () => {
    const id = 'a1b2';
    api.get(id).subscribe();
    api.create({ userName: 'lucia', displayName: 'Lucía', role: 'user' }).subscribe();
    api.reissueInvitation(id).subscribe();
    api.updateProfile(id, 'Lucía G.').subscribe();
    api.changeRole(id, 'admin').subscribe();
    api.issuePasswordReset(id).subscribe();
    api.unlock(id).subscribe();
    api.deactivate(id).subscribe();
    api.reactivate(id).subscribe();

    const seen = backend
      .match(() => true)
      .map((r) => `${r.request.method} ${r.request.urlWithParams} ${r.request.body === null ? '' : JSON.stringify(r.request.body)}`.trim());
    expect(seen).toEqual([
      'GET /api/admin/users/a1b2',
      'POST /api/admin/users {"userName":"lucia","displayName":"Lucía","role":"user"}',
      'POST /api/admin/users/a1b2/invitation',
      'PATCH /api/admin/users/a1b2 {"displayName":"Lucía G."}',
      'PUT /api/admin/users/a1b2/role {"role":"admin"}',
      'POST /api/admin/users/a1b2/password-reset',
      'POST /api/admin/users/a1b2/unlock',
      'POST /api/admin/users/a1b2/deactivate',
      'POST /api/admin/users/a1b2/reactivate',
    ]);
  });

  it('escapes the id in the route', () => {
    api.get('../x').subscribe();
    backend.expectOne('/api/admin/users/..%2Fx');
  });
});
