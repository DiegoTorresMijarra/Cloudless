import { Role } from '../../../shared/api/identity-api';
import { UserStatus } from '../../../shared/api/user-admin-api';

export const ROLE_LABELS: Readonly<Record<Role, string>> = {
  user: 'Usuario',
  admin: 'Administrador',
  superadmin: 'Superadministrador',
};

export const STATUS_LABELS: Readonly<Record<UserStatus, string>> = {
  pendingactivation: 'Pendiente de activación',
  active: 'Activo',
  deactivated: 'Desactivado',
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

export function assignableRoles(_actor: Role): readonly Role[] {
  return [];
}

export function allowedActions(_actor: Actor, _target: Target): AllowedActions {
  return {
    editProfile: false,
    changeRole: false,
    reissueInvitation: false,
    resetPassword: false,
    unlock: false,
    deactivate: false,
    reactivate: false,
  };
}
