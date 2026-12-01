import { AllowedActions, Target, allowedActions, assignableRoles } from './user-admin-rules';

const none: AllowedActions = {
  editProfile: false,
  changeRole: false,
  reissueInvitation: false,
  resetPassword: false,
  unlock: false,
  deactivate: false,
  reactivate: false,
};

const target = (over: Partial<Target> = {}): Target => ({ id: 't1', role: 'user', status: 'active', locked: false, ...over });

describe('user admin rules (identity.md section 10.4, Q19)', () => {
  it('lets a superadmin assign every role and an admin only user', () => {
    expect(assignableRoles('superadmin')).toEqual(['user', 'admin', 'superadmin']);
    expect(assignableRoles('admin')).toEqual(['user']);
    expect(assignableRoles('user')).toEqual([]);
  });

  it('gives an admin the actions on an active user, but not the role change', () => {
    expect(allowedActions({ id: 'a1', role: 'admin' }, target())).toEqual({
      ...none,
      editProfile: true,
      resetPassword: true,
      deactivate: true,
    });
  });

  it('shows an admin nothing to do on another admin or a superadmin (Q19)', () => {
    expect(allowedActions({ id: 'a1', role: 'admin' }, target({ role: 'admin', locked: true }))).toEqual(none);
    expect(allowedActions({ id: 'a1', role: 'admin' }, target({ role: 'superadmin' }))).toEqual(none);
  });

  it('lets a superadmin manage any account and change its role', () => {
    expect(allowedActions({ id: 's1', role: 'superadmin' }, target({ role: 'admin', locked: true }))).toEqual({
      ...none,
      editProfile: true,
      changeRole: true,
      resetPassword: true,
      unlock: true,
      deactivate: true,
    });
  });

  it('offers to regenerate the invitation only while pending', () => {
    const actions = allowedActions({ id: 's1', role: 'superadmin' }, target({ status: 'pendingactivation' }));
    expect(actions.reissueInvitation).toBe(true);
    expect(actions.resetPassword).toBe(false);
    expect(actions.deactivate).toBe(true);
  });

  it('offers only reactivation and the profile on a deactivated account', () => {
    expect(allowedActions({ id: 'a1', role: 'admin' }, target({ status: 'deactivated' }))).toEqual({
      ...none,
      editProfile: true,
      reactivate: true,
    });
  });

  it('on the own account offers only the profile: no role change, reset or deactivation', () => {
    expect(allowedActions({ id: 's1', role: 'superadmin' }, target({ id: 's1', role: 'superadmin' }))).toEqual({
      ...none,
      editProfile: true,
    });
    expect(allowedActions({ id: 'a1', role: 'admin' }, target({ id: 'a1', role: 'admin' }))).toEqual({
      ...none,
      editProfile: true,
    });
  });
});
