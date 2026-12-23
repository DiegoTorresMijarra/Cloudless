import { Me } from '../../shared/api/identity-api';

export interface MenuEntry {
  readonly label: string;
  readonly link: string;
  readonly description: string;
}

type Role = Me['role'];

interface Entry extends MenuEntry {
  readonly roles: readonly Role[];
}

const ADMINS: readonly Role[] = ['admin', 'superadmin'];
const INSTALLATION: readonly Role[] = ['superadmin'];

const entry = (link: string, roles: readonly Role[], label: string, description: string): Entry => ({ link: `/admin/${link}`, roles, label, description });

const ENTRIES: readonly Entry[] = [
  entry('users', ADMINS, $localize`Usuarios`, $localize`Alta, invitaciones, roles y desactivación de cuentas.`),
  entry('groups', ADMINS, $localize`Grupos`, $localize`Grupos de usuarios y sus miembros.`),
  entry('spaces', ADMINS, $localize`Espacios`, $localize`Espacios y sus propietarios.`),
  entry('quotas', ADMINS, $localize`Cuotas`, $localize`Cuotas por Espacio y por usuario.`),
  entry('audit', ADMINS, $localize`Auditoría`, $localize`Qué se ha hecho y quién lo ha hecho.`),
  entry('assignments', ['admin'], $localize`Mis asignaciones`, $localize`Los Espacios y usuarios que tienes asignados.`),
  entry('settings', INSTALLATION, $localize`Ajustes`, $localize`Ajustes de la instalación.`),
  entry('health', INSTALLATION, $localize`Salud`, $localize`Estado de la instalación.`),
  entry('oauth-clients', INSTALLATION, $localize`Clientes OAuth`, $localize`Aplicaciones que pueden pedir acceso.`),
];

/** Administration pages offered to a role (pwa.md section 3); the server is the one that denies. */
export function adminMenu(role: Role | undefined): readonly MenuEntry[] {
  return role ? ENTRIES.filter((e) => e.roles.includes(role)) : [];
}
