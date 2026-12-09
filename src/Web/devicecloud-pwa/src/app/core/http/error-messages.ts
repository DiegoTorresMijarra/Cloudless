import { ApiError } from './api-error';

/** Text shown to the user for a failed operation, plus one line per detail (for example each password rule). */
export interface UserMessage {
  readonly text: string;
  readonly details: readonly string[];
}

/** Spanish messages per stable error `code` (docs/modules/identity.md section 5, pwa.md section 6). */
const MESSAGES: Readonly<Record<string, string>> = {
  installation_code_invalid: 'El código de instalación no es válido',
  setup_already_completed: 'La instalación ya está configurada',
  invalid_username: 'El nombre de usuario debe tener entre 3 y 64 caracteres: letras sin tildes, números, punto, guion o guion bajo',
  invalid_display_name: 'El nombre visible no es válido',
  invalid_credentials: 'Usuario o contraseña incorrectos',
  invitation_invalid: 'El enlace no es válido o ha caducado',
  invalid_current_password: 'La contraseña actual no es correcta',
  password_policy_violation: 'La contraseña no cumple la política',
  session_revocation_failed:
    'La contraseña se cambió, pero no se pudieron cerrar tus demás sesiones. Ciérralas desde la lista de sesiones.',
  session_not_found: 'Esa sesión ya no existe',
  session_kind_not_allowed: 'Esta acción no está disponible para este tipo de sesión',
  interactive_session_required: 'Esta acción no está disponible',
  insufficient_role: 'No tienes permiso para hacer esto',
  user_not_active: 'La cuenta no está activa',
  username_taken: 'Ese nombre de usuario ya existe',
  role_not_assignable: 'No puedes asignar ese rol',
  user_not_manageable: 'No puedes gestionar esta cuenta',
  user_not_found: 'El usuario no existe',
  user_not_pending: 'La cuenta ya no está pendiente de activación',
  user_not_deactivated: 'La cuenta no está desactivada',
  last_superadmin: 'Debe quedar al menos un superadmin activo',
  cannot_change_own_role: 'No puedes cambiar tu propio rol',
  cannot_deactivate_self: 'No puedes desactivar tu propia cuenta',
  invalid_role: 'El rol no es válido',
  invalid_status: 'El estado no es válido',
  device_not_found: 'El Dispositivo no existe',
  device_not_relink_required: 'El Dispositivo ya no está pendiente de revincular',
  device_already_revoked: 'El Dispositivo ya está revocado',
  device_not_active: 'El Dispositivo ya no está activo',
  invalid_device_name: 'El nombre del Dispositivo debe tener entre 1 y 64 caracteres, sin caracteres de control',
  forbidden_scope_action: 'Un Token no puede tener las acciones share, admin ni token.issue',
  invalid_scope: 'El alcance no es válido: revisa los identificadores de Nodo y las acciones',
  invalid_token_kind: 'El tipo de Token no es válido',
  invalid_token_name: 'El nombre del Token no es válido',
  expiration_required: 'La caducidad es obligatoria y tiene que ser posterior a ahora',
  expiration_too_long: 'La caducidad supera el máximo que permite el servidor',
  token_not_found: 'El Token no existe',
  token_already_revoked: 'El Token ya está revocado',
  group_not_manageable: 'No puedes gestionar este grupo',
  group_name_taken: 'Ya existe un grupo con ese nombre',
  confirmation_required: 'Hay que confirmar la operación',
  not_an_admin: 'Esa cuenta no es un admin',
  target_not_assignable: 'Ese destino no se puede asignar a un admin',
  cannot_add_self: 'No puedes añadirte a ti mismo a un grupo',
  cannot_remove_self: 'No puedes quitarte a ti mismo de un grupo',
  group_not_found: 'El grupo no existe',
  invalid_group_name: 'El nombre del grupo no es válido',
  space_not_found: 'El Espacio no existe',
  space_deleting: 'El Espacio se está eliminando',
  assignment_not_found: 'La asignación ya no existe',
  superadmin_required: 'Solo un superadmin puede hacer esto',
  concurrent_update: 'Otra persona ha cambiado estos datos. Vuelve a cargarlos e inténtalo de nuevo',
};

/** One line per `reasons` entry of `password_policy_violation`. */
const PASSWORD_REASONS: Readonly<Record<string, string>> = {
  too_short: 'Debe tener al menos 12 caracteres.',
  too_long: 'Debe tener como mucho 128 caracteres.',
  contains_control_characters: 'No puede contener caracteres de control.',
  common_password: 'Es una contraseña demasiado común.',
  contains_username: 'No puede contener tu nombre de usuario.',
};

/** Names the messages need besides the code (for example the owner of `space_reachable_via_user`). */
export interface ErrorContext {
  readonly viaUserName?: string;
}

export function describeError(error: ApiError, context: ErrorContext = {}): UserMessage {
  if (error.status === 0) return { text: 'No se puede conectar con el servidor', details: [] };
  if (error.status === 429 || error.code === 'rate_limited') {
    const text =
      error.retryAfterSeconds !== null
        ? `Demasiados intentos. Vuelve a intentarlo dentro de ${error.retryAfterSeconds} segundos.`
        : 'Demasiados intentos. Espera un momento y vuelve a intentarlo.';
    return { text, details: [] };
  }
  if (error.code === 'space_reachable_via_user') {
    const owner = context.viaUserName ?? error.viaUserId ?? 'su propietario';
    return {
      text: `Este admin sigue llegando a este Espacio porque tiene asignado a su propietario, ${owner}. Quita primero esa asignación`,
      details: [],
    };
  }
  const known = error.code !== null ? MESSAGES[error.code] : undefined;
  if (known === undefined) return { text: `Algo ha fallado (${error.code ?? error.status})`, details: [] };
  const details =
    error.code === 'password_policy_violation'
      ? error.reasons.map((reason) => PASSWORD_REASONS[reason] ?? `No cumple la regla «${reason}».`)
      : [];
  return { text: known, details };
}
