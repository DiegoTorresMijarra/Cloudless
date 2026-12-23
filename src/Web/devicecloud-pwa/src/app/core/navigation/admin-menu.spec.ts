import { adminMenu } from './admin-menu';

describe('adminMenu (issue 0153)', () => {
  const labels = (role: Parameters<typeof adminMenu>[0]) => adminMenu(role).map((entry) => entry.label);

  it('offers the superadmin the eight entries', () => {
    expect(labels('superadmin')).toEqual(['Usuarios', 'Grupos', 'Espacios', 'Cuotas', 'Auditoría', 'Ajustes', 'Salud', 'Clientes OAuth']);
  });

  it('offers an admin neither Ajustes, Salud nor Clientes OAuth, and keeps Mis asignaciones', () => {
    expect(labels('admin')).toEqual(['Usuarios', 'Grupos', 'Espacios', 'Cuotas', 'Auditoría', 'Mis asignaciones']);
  });

  it('offers a user nothing', () => {
    expect(labels('user')).toEqual([]);
    expect(labels(undefined)).toEqual([]);
  });

  it('links each entry under /admin', () => {
    expect(adminMenu('superadmin').map((entry) => entry.link)).toEqual(
      ['users', 'groups', 'spaces', 'quotas', 'audit', 'settings', 'health', 'oauth-clients'].map((page) => `/admin/${page}`),
    );
  });
});
