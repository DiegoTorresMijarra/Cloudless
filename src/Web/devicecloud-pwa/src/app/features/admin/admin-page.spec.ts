import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { Me } from '../../shared/api/identity-api';
import { settle } from '../form-testing';
import { AdminPage } from './admin-page';

const me = (role: Me['role']): Me => ({ id: 'x', userName: 'x', displayName: 'X', role, principalType: 'user' });

describe('AdminPage (issue 0095 links)', () => {
  async function links(role: Me['role']) {
    TestBed.configureTestingModule({
      providers: [provideRouter([{ path: 'admin', component: AdminPage }]), { provide: AuthService, useValue: { user: signal(me(role)) } }],
    });
    const harness = await RouterTestingHarness.create('/admin');
    await settle(harness.fixture);
    return Array.from((harness.routeNativeElement as HTMLElement).querySelectorAll('a')).map((a) => a.getAttribute('href'));
  }

  it('offers the superadmin Usuarios and Grupos, not Mis asignaciones', async () => {
    const hrefs = await links('superadmin');
    expect(hrefs).toContain('/admin/users');
    expect(hrefs).toContain('/admin/groups');
    expect(hrefs).not.toContain('/admin/assignments');
  });

  it('offers an admin Usuarios, Grupos and Mis asignaciones', async () => {
    expect(await links('admin')).toEqual(expect.arrayContaining(['/admin/users', '/admin/groups', '/admin/assignments']));
  });

  it('offers the superadmin the eight pages of the menu (issue 0153)', async () => {
    expect(await links('superadmin')).toEqual(
      ['users', 'groups', 'spaces', 'quotas', 'audit', 'settings', 'health', 'oauth-clients'].map((page) => `/admin/${page}`),
    );
  });

  it('offers an admin no page of the installation (issue 0153)', async () => {
    const hrefs = await links('admin');
    expect(hrefs).toContain('/admin/audit');
    for (const page of ['settings', 'health', 'oauth-clients']) expect(hrefs).not.toContain(`/admin/${page}`);
  });

  it('offers a user none of them', async () => {
    expect(await links('user')).toEqual([]);
  });
});
