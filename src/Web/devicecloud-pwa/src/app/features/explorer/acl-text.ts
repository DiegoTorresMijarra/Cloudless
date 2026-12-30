import { AclTemplate, PermissionReason } from '../../shared/api/acl-api';
import { NodeAction } from '../../shared/api/node-api';
import { ACTION_LABELS } from '../../shared/ui/action-labels';

export { ACTION_LABELS };

/** Order of the catalog of actions (`authorization.md` 2.3). */
export const ACTION_ORDER: readonly NodeAction[] = ['read', 'write', 'delete', 'restore', 'move', 'history', 'share', 'admin', 'backup.manage', 'token.issue'];

export const TEMPLATE_LABELS: Readonly<Record<AclTemplate['name'], string>> = {
  reader: $localize`Lector`,
  editor: $localize`Editor`,
  manager: $localize`Gestor`,
};

export const REASON_LABELS: Readonly<Record<PermissionReason, string>> = {
  owner: $localize`es propietario del Espacio`,
  superadmin: $localize`es superadministrador`,
  admin_assignment: $localize`administra el Espacio por asignación`,
  privileged: $localize`su rol tiene acceso privilegiado`,
  allowed_by_ace: $localize`lo concede una ACE`,
  denied_by_ace: $localize`lo deniega una ACE`,
  not_granted_by_ace: $localize`no lo concede la ACE`,
  no_ace: $localize`no hay ninguna ACE que se aplique`,
};

export const actionList = (actions: readonly NodeAction[]): string => actions.map((a) => ACTION_LABELS[a]).join(', ');
