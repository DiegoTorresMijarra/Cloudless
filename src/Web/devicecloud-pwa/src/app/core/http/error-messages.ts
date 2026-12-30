import { formatBytes } from '../../shared/ui/format';
import { ApiError } from './api-error';

/** Text shown to the user for a failed operation, plus one line per detail (for example each password rule). */
export interface UserMessage {
  readonly text: string;
  readonly details: readonly string[];
}

export const CONFIDENTIAL_LOOPBACK_TEXT = $localize`Un cliente confidencial necesita https: no admite 127.0.0.1, [::1] ni localhost`;

/** Spanish messages per stable error `code` (docs/modules/identity.md section 5, pwa.md section 6). */
const MESSAGES: Readonly<Record<string, string>> = {
  installation_code_invalid: $localize`El código de instalación no es válido`,
  setup_already_completed: $localize`La instalación ya está configurada`,
  invalid_username: $localize`El nombre de usuario debe tener entre 3 y 64 caracteres: letras sin tildes, números, punto, guion o guion bajo`,
  invalid_display_name: $localize`El nombre visible no es válido`,
  invalid_credentials: $localize`Usuario o contraseña incorrectos`,
  invitation_invalid: $localize`El enlace no es válido o ha caducado`,
  invalid_current_password: $localize`La contraseña actual no es correcta`,
  password_policy_violation: $localize`La contraseña no cumple la política`,
  reauthentication_required: $localize`Vuelve a escribir tu contraseña para aprobar`,
  reauthentication_invalid: $localize`Vuelve a escribir tu contraseña para aprobar`,
  account_locked: $localize`Tu cuenta está bloqueada temporalmente`,
  approval_expired: $localize`La solicitud ha caducado`,
  approval_not_pending: $localize`La solicitud ya se ha decidido`,
  approval_params_mismatch: $localize`La solicitud ha cambiado; vuelve a abrirla`,
  approval_stale: $localize`Ha cambiado desde que la abriste; revísala otra vez`,
  approval_owner_only: $localize`Solo su dueño puede decidir esta solicitud`,
  session_revocation_failed:
    $localize`La contraseña se cambió, pero no se pudieron cerrar tus demás sesiones. Ciérralas desde la lista de sesiones.`,
  session_not_found: $localize`Esa sesión ya no existe`,
  session_kind_not_allowed: $localize`Esta acción no está disponible para este tipo de sesión`,
  interactive_session_required: $localize`Esta acción no está disponible`,
  insufficient_role: $localize`No tienes permiso para hacer esto`,
  user_not_active: $localize`La cuenta no está activa`,
  username_taken: $localize`Ese nombre de usuario ya existe`,
  role_not_assignable: $localize`No puedes asignar ese rol`,
  user_not_manageable: $localize`No puedes gestionar esta cuenta`,
  user_not_found: $localize`El usuario no existe`,
  user_not_pending: $localize`La cuenta ya no está pendiente de activación`,
  user_not_deactivated: $localize`La cuenta no está desactivada`,
  last_superadmin: $localize`Debe quedar al menos un superadmin activo`,
  cannot_change_own_role: $localize`No puedes cambiar tu propio rol`,
  cannot_deactivate_self: $localize`No puedes desactivar tu propia cuenta`,
  invalid_role: $localize`El rol no es válido`,
  invalid_status: $localize`El estado no es válido`,
  device_not_found: $localize`El Dispositivo no existe`,
  device_not_relink_required: $localize`El Dispositivo ya no está pendiente de revincular`,
  device_already_revoked: $localize`El Dispositivo ya está revocado`,
  invalid_bandwidth_limit: $localize`El límite de subida está fuera del rango admitido`,
  device_settings_not_manageable: $localize`Solo el propietario puede cambiar los ajustes de este Dispositivo`,
  device_not_active: $localize`El Dispositivo ya no está activo`,
  invalid_device_name: $localize`El nombre del Dispositivo debe tener entre 1 y 64 caracteres, sin caracteres de control`,
  forbidden_scope_action: $localize`Un Token no puede tener las acciones share, admin ni token.issue`,
  invalid_scope: $localize`El alcance no es válido: revisa los identificadores de Nodo y las acciones`,
  grant_scope_required: $localize`Elige al menos una carpeta y una acción`,
  grant_not_found: $localize`Esta conexión ya no existe`,
  grant_version_mismatch: $localize`Otra persona cambió esta conexión; revisa los datos`,
  invalid_redirect_uri: $localize`Alguna dirección de retorno no es válida: usa https, o http solo en 127.0.0.1 o localhost, sin comodines ni fragmentos`,
  client_not_found: $localize`El cliente OAuth no existe`,
  client_type_immutable: $localize`El tipo de cliente no se puede cambiar; registra otro`,
  client_is_first_party: $localize`Los clientes de Device Cloud no se pueden cambiar`,
  client_disabled: $localize`El cliente está desactivado`,
  client_not_confidential: $localize`El cliente es público: no tiene secreto`,
  consent_request_invalid: $localize`Esta solicitud de acceso no es válida o ha caducado`,
  invalid_token_kind: $localize`El tipo de Token no es válido`,
  invalid_token_name: $localize`El nombre del Token no es válido`,
  expiration_required: $localize`La caducidad es obligatoria y tiene que ser posterior a ahora`,
  expiration_too_long: $localize`La caducidad supera el máximo que permite el servidor`,
  token_not_found: $localize`El Token no existe`,
  token_already_revoked: $localize`El Token ya está revocado`,
  group_not_manageable: $localize`No puedes gestionar este grupo`,
  group_name_taken: $localize`Ya existe un grupo con ese nombre`,
  invalid_policy: $localize`La política no es válida: el máximo de Versiones va de 1 a 1000 y el de días de 1 a 3650`,
  invalid_trash_days: $localize`Los días de papelera no son válidos: van de 1 a 3650`,
  confirmation_required: $localize`Hay que confirmar la operación`,
  not_an_admin: $localize`Esa cuenta no es un admin`,
  target_not_assignable: $localize`Ese destino no se puede asignar a un admin`,
  cannot_add_self: $localize`No puedes añadirte a ti mismo a un grupo`,
  cannot_remove_self: $localize`No puedes quitarte a ti mismo de un grupo`,
  group_not_found: $localize`El grupo no existe`,
  invalid_group_name: $localize`El nombre del grupo no es válido`,
  space_not_found: $localize`El Espacio no existe`,
  space_deleting: $localize`El Espacio se está eliminando`,
  space_not_manageable: $localize`No puedes gestionar este Espacio`,
  cannot_take_ownership: $localize`No puedes nombrarte propietario de este Espacio`,
  owner_change_requires_superadmin: $localize`Solo un superadmin puede dar este Espacio a esa persona`,
  personal_space_owner_fixed: $localize`El propietario de un Espacio personal no se puede cambiar`,
  space_owner_changed: $localize`El propietario del Espacio ha cambiado mientras tanto. Revísalo y vuelve a intentarlo`,
  space_name_taken: $localize`Ya existe un Espacio con ese nombre`,
  owner_not_active: $localize`La persona elegida como propietaria no está activa`,
  invalid_quota: $localize`La cuota no es válida`,
  invalid_owner: $localize`El propietario no es válido`,
  confirmation_mismatch: $localize`El nombre escrito no coincide con el del Espacio`,
  personal_space_in_use: $localize`No se puede eliminar el Espacio personal de una cuenta activa`,
  target_not_active: $localize`La persona elegida no está activa`,
  same_user: $localize`Elige una persona distinta`,
  assignment_not_found: $localize`La asignación ya no existe`,
  superadmin_required: $localize`Solo un superadmin puede hacer esto`,
  concurrent_update: $localize`Otra persona ha cambiado estos datos. Vuelve a cargarlos e inténtalo de nuevo`,
  move_requires_superadmin: $localize`Solo el superadmin puede mover este contenido a ese Espacio`,
  device_root_cross_space_move: 
    $localize`Las carpetas de Dispositivo no se pueden mover a otro Espacio, ni se puede mover nada desde otro Espacio a una de ellas`,
  move_too_large: $localize`Hay demasiados elementos para moverlos de una vez; muévelos por partes`,
  purge_in_progress: $localize`Se está purgando; inténtalo cuando termine`,
  search_query_too_short: $localize`Escribe un texto de búsqueda más largo`,
  zip_too_large: $localize`La carpeta es demasiado grande para descargarla en ZIP`,
  too_many_zip_downloads: $localize`Ya hay descargas en ZIP en curso`,
  content_ticket_invalid: $localize`El enlace de descarga ha caducado`,
  zip_scan_limit_exceeded: $localize`La carpeta es demasiado grande para revisarla; usa el export a disco`,
  invalid_cursor: $localize`La lista se recarga desde el principio`,
  name_conflict: $localize`Ya existe un elemento con ese nombre`,
  too_many_registered_uploads: $localize`Tienes demasiadas subidas pendientes; espera a que terminen`,
  user_staging_limit: $localize`Tus subidas en curso ocupan todo el espacio temporal que puedes usar; espera a que terminen`,
  staging_full: $localize`El servidor no tiene espacio temporal libre para subidas; inténtalo más tarde`,
  invalid_setting_value: $localize`El valor del ajuste no es válido`,
  setting_version_mismatch: $localize`Otra persona ha cambiado este ajuste: se recarga y vuelves a guardar`,
  run_not_manageable: $localize`Solo el propietario o el superadmin`,
  run_not_active: $localize`La Ejecución ya había terminado`,
  pending_deletion_not_pending: $localize`Este borrado ya no está pendiente de aprobación`,
  notice_not_found: $localize`El aviso ya no existe`,
  approval_version_required: $localize`La solicitud ha cambiado: se recarga y vuelves a decidir`,
  invalid_batch: $localize`No se pudo enviar el lote`,
  batch_too_large: $localize`El lote es demasiado grande`,
  file_too_large: $localize`El fichero es demasiado grande`,
  invalid_name: $localize`El nombre no es válido: de 1 a 255 caracteres, sin «/»`,
  node_in_trash: $localize`Ese elemento está en la papelera`,
  version_already_current: $localize`Esa versión ya es la actual`,
  cannot_delete_current_version: $localize`La versión actual no se puede borrar`,
  version_not_found: $localize`Esa versión ya no existe`,
  package_not_found: $localize`El paquete ya no está en el servidor: recarga la página`,
  parent_in_trash: $localize`La carpeta de origen está en la papelera: restáurala primero`,
  not_in_trash: $localize`Este elemento ya no está en la papelera`,
  not_a_trash_root: $localize`Este elemento ya no está en la papelera`,
  device_root_conflict: $localize`Ya hay una carpeta activa de ese Dispositivo en este Espacio`,
  root_node_immutable: $localize`La carpeta raíz de un Espacio no se puede cambiar`,
  node_action_denied: $localize`No tienes permiso para hacer esto`,
  invalid_schedule: $localize`La pauta no es válida: revisa la frecuencia, la expresión y la zona horaria (mínimo 15 minutos)`,
  invalid_filter: $localize`Algún filtro no es válido`,
  too_many_sources: $localize`Un Job admite como mucho 20 carpetas de origen`,
  job_name_taken: $localize`Ya hay un Job con ese nombre en este Dispositivo`,
  source_name_taken: $localize`Dos carpetas de origen tienen el mismo nombre`,
  job_limit_reached: $localize`Has llegado al máximo de Jobs`,
  device_root_in_trash: $localize`La carpeta de este Dispositivo está en la papelera: restáurala primero`,
  job_disabled: $localize`El Job está desactivado: actívalo para ejecutarlo`,
  invalid_move: $localize`No se puede mover una carpeta dentro de sí misma`,
  parent_not_folder: $localize`El destino no es una carpeta`,
  max_depth_exceeded: $localize`Hay demasiadas carpetas una dentro de otra`,
  device_root_nesting: $localize`Una carpeta de Dispositivo no puede estar dentro de otra`,
  not_a_folder: $localize`Ese elemento no es una carpeta`,
  share_exceeds_own_permissions: $localize`No puedes conceder ni quitar permisos que tú no tienes`,
  ace_affects_self: $localize`No puedes cambiar tus propios permisos ni los de tus grupos`,
  principal_not_active: $localize`La persona o el grupo no está activo`,
  acl_too_large: $localize`La carpeta ya tiene el máximo de entradas de permisos`,
  empty_ace: $localize`Marca al menos un permiso`,
  conflicting_flags: $localize`Una acción no puede permitirse y denegarse a la vez`,
  inheritance_not_applicable: $localize`La raíz de un Espacio no hereda permisos`,
  invalid_audit_query: $localize`La consulta no es válida. Revisa los filtros\: «Desde» no puede ser posterior a «Hasta» y el rango máximo de fechas es de 366 días, salvo que el servidor tenga otro configurado`,
};

/** Q100, issue 0169: the same text for the local check and for the server answer. */
export const NETWORK_PATH_TEXT = $localize`Las unidades de red no se pueden copiar en esta versión: elige una carpeta de un disco del equipo`;
export const PATH_FORMAT_TEXT = $localize`La ruta no tiene un formato válido`;

/** Messages per `code` of the native bridge (app-android.md section 9, pwa.md section 6). */
const BRIDGE_MESSAGES: Readonly<Record<string, string>> = {
  invalid_server_url: $localize`La dirección no es válida: escribe una dirección que empiece por https://`,
  server_not_reachable: $localize`No se pudo conectar con el servidor. Revisa la dirección, la red y el certificado`,
  server_change_requires_unlink: $localize`Para cambiar de servidor, desvincula antes este dispositivo`,
  cancelled_by_user: $localize`Cancelado: no se ha cambiado nada`,
  not_configured: $localize`Configura primero la dirección del servidor`,
  bridge_unsupported: $localize`Actualiza «Android System WebView» (o Chrome) en este dispositivo y vuelve a abrir la app.`,
  invalid_grant: $localize`El código de vinculación ha caducado o ya se usó: genera uno nuevo`,
  link_outcome_unknown: $localize`No se sabe si el dispositivo quedó vinculado: compruébalo en «Dispositivos» antes de repetir`,
  network: $localize`No se pudo conectar con el servidor. Comprueba la conexión y vuelve a intentarlo`,
  link_rejected: $localize`Se canceló: el móvil no hace copias para esa cuenta`,
  credential_not_persisted: $localize`No se pudo guardar la credencial en este dispositivo: libera espacio y vuelve a intentarlo`,
  permission_denied: $localize`No se concedió el permiso`,
  unsupported_provider: $localize`Esa carpeta no se puede copiar: elige una del almacenamiento del dispositivo`,
  run_in_progress: $localize`Hay una copia en marcha que no termina de parar. Espera un minuto y vuelve a intentarlo.`,
  regrant_mismatch: $localize`La carpeta elegida no es la de este origen: vuelve a elegir la misma`,
  update_signature_mismatch: $localize`Este paquete no es una actualización válida de la app instalada`,
  update_hash_mismatch: $localize`El APK descargado está dañado: vuelve a descargarlo`,
  unknown_sources_not_allowed: $localize`Permite «instalar apps desconocidas» para esta app en los ajustes de Android y vuelve a intentarlo`,
};

/** `data` is the one of the rejected call (`bridgeErrorData`). */
export function describeBridgeError(code: string | null, data?: { readonly revoked?: boolean; readonly failure?: string } | null): string {
  if (code === 'link_rejected' && data?.revoked === false) {
    return $localize`Se canceló: el móvil no hace copias para esa cuenta. El Dispositivo quedó en el servidor: revócalo desde «Dispositivos»`;
  }
  // Without `data` the reason is unknown: the signing key is the one the issue asks to name (0251).
  if (code === 'update_signature_mismatch' && (data?.failure ?? 'signature') === 'signature') {
    return $localize`El APK descargado no está firmado con la misma clave que esta app: no se instala`;
  }
  return (code !== null ? BRIDGE_MESSAGES[code] : undefined) ?? $localize`No se pudo completar la operación en el móvil`;
}

/** One line per `reasons` entry of `password_policy_violation`. */
const PASSWORD_REASONS: Readonly<Record<string, string>> = {
  too_short: $localize`Debe tener al menos 12 caracteres.`,
  too_long: $localize`Debe tener como mucho 128 caracteres.`,
  contains_control_characters: $localize`No puede contener caracteres de control.`,
  common_password: $localize`Es una contraseña demasiado común.`,
  contains_username: $localize`No puede contener tu nombre de usuario.`,
};

/** Names the messages need besides the code (for example the owner of `space_reachable_via_user`). */
export interface ErrorContext {
  readonly viaUserName?: string;
}

export function describeError(error: ApiError, context: ErrorContext = {}): UserMessage {
  if (error.status === 0 || (error.status === 504 && error.code === null)) return { text: $localize`No se puede conectar con el servidor`, details: [] };
  if (error.code === 'invalid_redirect_uri' && error.reason === 'loopback_not_allowed_for_confidential') {
    return { text: CONFIDENTIAL_LOOPBACK_TEXT, details: [] };
  }
  // Asked from the Versions panel, where the File is in sight: it is the Version that is gone.
  if (error.code === 'version_not_found') return { text: MESSAGES['version_not_found'], details: [] };
  // Listed in the catalog the user is looking at: it was removed from the server since.
  if (error.code === 'package_not_found') return { text: MESSAGES['package_not_found'], details: [] };
  if (error.status === 404 && (error.code === null || error.code.endsWith('_not_found'))) {
    // The same text whether it does not exist or there is no access: the server does not tell them apart (Q90).
    return { text: $localize`No existe o no tienes acceso`, details: [] };
  }
  if (error.code === 'grant_version_mismatch') return { text: MESSAGES['grant_version_mismatch'], details: [] };
  if (error.status === 412) return { text: $localize`Otra persona lo cambió; revisa los datos`, details: [] };
  if (error.code === 'rate_limited') {
    const text =
      error.retryAfterSeconds !== null
        ? $localize`Demasiados intentos. Vuelve a intentarlo dentro de ${error.retryAfterSeconds} segundos.`
        : $localize`Demasiados intentos. Espera un momento y vuelve a intentarlo.`;
    return { text, details: [] };
  }
  if (error.code === 'space_reachable_via_user') {
    const owner = context.viaUserName ?? error.viaUserId ?? $localize`su propietario`;
    return {
      text: $localize`Este admin sigue llegando a este Espacio porque tiene asignado a su propietario, ${owner}. Quita primero esa asignación`,
      details: [],
    };
  }
  if (error.code === 'quota_exceeded') return { text: quotaText(error), details: [] };
  if (error.code === 'invalid_client_path') {
    const text =
      error.reason === 'network_path_not_supported'
        ? NETWORK_PATH_TEXT
        : PATH_FORMAT_TEXT;
    return { text, details: [] };
  }
  const known = error.code !== null ? MESSAGES[error.code] : undefined;
  if (known === undefined && (error.status === 429 || error.status === 503)) return { text: busyText(error), details: [] };
  if (known === undefined) return { text: $localize`Algo ha fallado (${error.code ?? error.status})`, details: [] };
  const details =
    error.code === 'password_policy_violation'
      ? error.reasons.map((reason) => PASSWORD_REASONS[reason] ?? $localize`No cumple la regla «${reason}».`)
      : limitDetails(error);
  return { text: known, details };
}

function busyText({ retryAfterSeconds }: ApiError): string {
  return retryAfterSeconds !== null
    ? $localize`El servidor está ocupado; inténtalo en ${retryAfterSeconds} s`
    : $localize`El servidor está ocupado; inténtalo en unos segundos`;
}

function quotaText({ quota = [] }: ApiError): string {
  const space = quota.some((q) => q.scope === 'space');
  const user = quota.some((q) => q.scope === 'user');
  const where =
    space && user
      ? $localize`No hay espacio en el Espacio ni en tu cuota`
      : user
        ? $localize`No hay espacio en tu cuota`
        : space
          ? $localize`No hay espacio en el Espacio`
          : $localize`No hay espacio en el Espacio (o en tu cuota)`;
  const missing = Math.max(0, ...quota.map((q) => q.missingBytes ?? 0));
  return missing > 0 ? $localize`${where}\: faltan ${formatBytes(missing)}` : where;
}

function limitDetails({ limits = {} }: ApiError): string[] {
  const { maxItems, maxFiles, maxBytes } = limits;
  const count = new Intl.NumberFormat('es');
  return [
    ...(maxItems !== undefined ? [$localize`Máximo de elementos: ${count.format(maxItems)}.`] : []),
    ...(maxFiles !== undefined ? [$localize`Máximo de ficheros: ${count.format(maxFiles)}.`] : []),
    ...(maxBytes !== undefined ? [$localize`Tamaño máximo: ${formatBytes(maxBytes)}.`] : []),
  ];
}
