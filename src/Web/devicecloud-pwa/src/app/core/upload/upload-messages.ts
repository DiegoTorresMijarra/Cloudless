import { formatBytes } from '../../shared/ui/format';
import { ApiError } from '../http/api-error';
import { describeError } from '../http/error-messages';

const DENIED = $localize`No tienes permiso para subir aquí`;

const MESSAGES: Readonly<Record<string, string>> = {
  denied: DENIED,
  node_action_denied: DENIED,
  upload_gone: $localize`La subida ya no existe en el servidor`,
  upload_not_found: $localize`La subida ya no existe en el servidor`,
  hash_mismatch: $localize`El contenido recibido no coincide con el fichero`,
  name_conflict: $localize`Ya existe un elemento con ese nombre`,
  node_in_trash: $localize`La carpeta está en la papelera`,
  file_too_large: $localize`El fichero es demasiado grande`,
  quota_exceeded: $localize`No hay espacio en el Espacio o en tu cuota`,
  invalid_path: $localize`El nombre no es válido`,
  duplicate_entry: $localize`Ese nombre está repetido en la selección`,
  blob_unavailable: $localize`El almacenamiento no está disponible`,
  storage_busy: $localize`El almacenamiento está ocupado`,
  too_many_uploads: $localize`Hay demasiadas subidas a la vez`,
  too_many_registered_uploads: $localize`Hay demasiadas subidas pendientes`,
};

export const invalidName = (): string => MESSAGES['invalid_path'];
export const fileTooLarge = (): string => MESSAGES['file_too_large'];
export const unreadableFile = (): string => $localize`No se ha podido leer el fichero: se ha movido, borrado o cambiado`;
export const waitingForConnection = (): string => $localize`Esperando a la conexión`;

/** The text of a failed item of the queue. */
export function uploadMessage(code: string | null, status: number): string {
  if (code && code in MESSAGES) return MESSAGES[code];
  if (status === 403) return DENIED;
  if (status === 0) return $localize`No se pudo conectar con el servidor`;
  return describeError({ status, code: code ?? undefined } as ApiError).text;
}

export function quotaMessage(quota: ApiError['quota']): string {
  const scope = quota?.find((q) => q.scope === 'space') ?? quota?.[0];
  if (!scope) return MESSAGES['quota_exceeded'];
  const missing = formatBytes(scope.missingBytes ?? 0);
  return scope.scope === 'space'
    ? $localize`No hay espacio: faltan ${missing}:bytes: en el Espacio`
    : $localize`No hay espacio: faltan ${missing}:bytes: en tu cuota`;
}
