import { Role } from '../../../shared/api/identity-api';
import { UserStatus } from '../../../shared/api/user-admin-api';

export const ROLE_LABELS: Readonly<Record<Role, string>> = {
  user: $localize`Usuario`,
  admin: $localize`Administrador`,
  superadmin: $localize`Superadministrador`,
};

export const STATUS_LABELS: Readonly<Record<UserStatus, string>> = {
  pendingactivation: $localize`Pendiente de activación`,
  active: $localize`Activo`,
  deactivated: $localize`Desactivado`,
};

export interface Actor {
  readonly id: string;
  readonly role: Role;
}

export interface Target {
  readonly id: string;
  readonly role: Role;
  readonly status: UserStatus;
  readonly locked: boolean;
}

export interface AllowedActions {
  readonly editProfile: boolean;
  readonly changeRole: boolean;
  readonly reissueInvitation: boolean;
  readonly resetPassword: boolean;
  readonly unlock: boolean;
  readonly deactivate: boolean;
  readonly reactivate: boolean;
}

/** Roles the actor may give to a new account: a superadmin any, an admin only `user` (provisional rule Q19). */
export function assignableRoles(actor: Role): readonly Role[] {
  if (actor === 'superadmin') return ['user', 'admin', 'superadmin'];
  if (actor === 'admin') return ['user'];
  return [];
}

/**
 * Actions shown on the detail of `target`. The server decides (identity.md section 10.4); this only hides what it would
 * refuse: an admin manages only `user` accounts (Q19), nobody changes their own role or deactivates themselves, and the
 * own password is changed from /account, not with a reset link.
 */
export function allowedActions(actor: Actor, target: Target): AllowedActions {
  const self = actor.id === target.id;
  const manageable = actor.role === 'superadmin' || (actor.role === 'admin' && target.role === 'user');
  const manage = manageable && !self;
  return {
    editProfile: manageable || self,
    changeRole: actor.role === 'superadmin' && !self,
    reissueInvitation: manage && target.status === 'pendingactivation',
    resetPassword: manage && target.status === 'active',
    unlock: manage && target.locked,
    deactivate: manage && target.status !== 'deactivated',
    reactivate: manage && target.status === 'deactivated',
  };
}
