import { ApprovalStatus } from '../../shared/api/approvals-api';
import { describeError } from '../../core/http/error-messages';
import { untrustedText } from '../../shared/ui/untrusted-text';

export const clean = (value: string | null | undefined, max = 200) => untrustedText(value ?? '', max);

export const STATUS_LABELS: Readonly<Record<ApprovalStatus, string>> = {
  pending: $localize`Pendiente`,
  executing: $localize`En curso`,
  succeeded: $localize`Hecho`,
  failed: $localize`Fallida`,
  rejected: $localize`Rechazada`,
  cancelled: $localize`Cancelada`,
  expired: $localize`Caducada`,
  interrupted: $localize`Interrumpida`,
};

const REQUESTERS: Readonly<Record<string, string>> = {
  token: $localize`Token de IA`,
  clientGrant: $localize`Cliente OAuth`,
};

export const requesterKind = (kind: string | null | undefined) =>
  kind && Object.hasOwn(REQUESTERS, kind) ? REQUESTERS[kind] : $localize`Credencial de IA`;

export const EXPIRED_TEXT = $localize`Ha caducado; la IA tendrá que pedirla otra vez`;
export const INTERRUPTED_TEXT = $localize`No sabemos si se completó: comprueba el resultado`;

/** The operation threw or ran out of time (`Execution.cs`): part of it may be done. */
const UNSURE_TEXT = $localize`No se sabe si llegó a hacerse algo; compruébalo antes de pedirlo otra vez`;
export const UNSURE_CODES: readonly string[] = ['timeout', 'execution_failed'];

const FAILURES: Readonly<Record<string, string>> = {
  timeout: UNSURE_TEXT,
  execution_failed: UNSURE_TEXT,
  invalid_request: $localize`La petición no está bien formada; no se ha hecho nada`,
  node_not_found: $localize`El elemento ya no existe o no tienes acceso a él; no se ha hecho nada`,
  principal_not_found: $localize`El usuario o grupo ya no existe; no se ha hecho nada`,
  scope_exceeds_requester: $localize`Pide más alcance del que tiene la credencial que lo pidió; no se ha hecho nada`,
  expiration_exceeds_requester: $localize`Pide caducar más tarde que la credencial que lo pidió; no se ha hecho nada`,
  user_management_not_allowed: $localize`Quien lo pidió no puede gestionar usuarios; no se ha hecho nada`,
  ace_not_found: $localize`Ese permiso ya no existe; no se ha hecho nada`,
  invalid_principal_type: $localize`El tipo de usuario o grupo no es válido; no se ha hecho nada`,
  invalid_action: $localize`Alguno de los permisos pedidos no existe; no se ha hecho nada`,
  cross_space_move_not_allowed: $localize`No se puede mover a otro Espacio; no se ha hecho nada`,
  not_a_file: $localize`El elemento no es un Fichero; no se ha hecho nada`,
  blob_unavailable: $localize`El contenido que se iba a escribir ya no está disponible; no se ha hecho nada`,
  device_root_read_only_for_ai: $localize`Una IA no puede escribir en la carpeta de un Dispositivo; no se ha hecho nada`,
  content_too_large: $localize`El contenido es demasiado grande; no se ha hecho nada`,
  job_not_found: $localize`El Job ya no existe o no tienes acceso a él; no se ha hecho nada`,
  run_not_found: $localize`La Ejecución ya no existe o no tienes acceso a ella; no se ha hecho nada`,
  revision_required: $localize`Falta la revisión del Job; no se ha hecho nada`,
  revision_mismatch: $localize`El Job ha cambiado desde la petición; no se ha hecho nada`,
  invalid_path: $localize`Alguna ruta no es válida; no se ha hecho nada`,
  job_not_authorized: $localize`El Job ya no tiene permiso para escribir en su destino; no se ha hecho nada`,
  job_target_unavailable: $localize`La carpeta de destino del Job no está disponible; no se ha hecho nada`,
  approval_target_changed: $localize`Lo que se iba a cambiar ha cambiado desde la petición; no se ha hecho nada`,
  acl_version_mismatch: $localize`Lo que se iba a cambiar ha cambiado desde la petición; no se ha hecho nada`,
  requester_revoked: $localize`La credencial que lo pidió se ha revocado; no se ha hecho nada`,
  out_of_requester_scope: $localize`Queda fuera de lo que puede hacer quien lo pidió; no se ha hecho nada`,
};

/** Why an approved operation failed: its own codes, or the message of the use case code. */
export function failureText(code: string | null | undefined): string {
  if (!code) return $localize`La operación ha fallado`;
  return FAILURES[code] ?? describeError({ status: 409, code, reasons: [], retryAfterSeconds: null } as unknown as Parameters<typeof describeError>[0]).text;
}

/** Operations that only create something new: the rest, and any unknown one, ask for the checkbox. */
const HARMLESS = new Set(['backup.create_job']);

export const needsCheck = (operation: string) => !HARMLESS.has(operation);
