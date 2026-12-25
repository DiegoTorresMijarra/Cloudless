/** Why a Run ended (backup.md 2.3). */
const END_REASONS: Readonly<Record<string, string>> = {
  quota_exceeded: $localize`sin cuota suficiente`,
  space_deleting: $localize`el Espacio de destino se está eliminando`,
  device_relink_required: $localize`hay que volver a vincular el Dispositivo`,
  agent_reported_failure: $localize`el equipo informó de un fallo`,
  user_stopped: $localize`cancelada por el usuario`,
  cancelled_by_superadmin: $localize`cancelada por el superadmin`,
  job_deleted: $localize`se eliminó el Job`,
  device_revoked: $localize`se revocó el Dispositivo`,
  user_deactivated: $localize`se desactivó el usuario`,
  inactive: $localize`el equipo dejó de responder`,
  max_duration: $localize`superó la duración máxima`,
  reservation_released: $localize`se liberó el espacio reservado`,
  server_restored: $localize`el servidor se restauró desde una copia de seguridad`,
};

/** Texts of the incidences of a Run: server codes and `client_*` codes of the agent (agente-pc.md 4.10). */
function incidents(source: string): Readonly<Record<string, string>> {
  // The counters by code have no origin to name.
  const name = source ? `«${source}»` : $localize`del Job`;
  return {
    invalid_path: $localize`La ruta no es válida`,
    invalid_name: $localize`El nombre no es válido`,
    unknown_source: $localize`El origen no pertenece al Job`,
    duplicate_entry: $localize`El fichero se envió dos veces`,
    name_conflict: $localize`Ya existe otro elemento con ese nombre`,
    invalid_size: $localize`El tamaño no es válido`,
    invalid_mtime: $localize`La fecha de modificación no es válida`,
    invalid_hash: $localize`La huella del contenido no es válida`,
    max_depth_exceeded: $localize`La carpeta tiene demasiados niveles`,
    future_mtime: $localize`La fecha de modificación está en el futuro`,
    node_in_trash: $localize`El elemento está en la papelera`,
    denied: $localize`Sin permiso para escribirlo`,
    not_a_file: $localize`En el servidor hay algo que no es un fichero`,
    outside_source: $localize`Está fuera de la carpeta del origen`,
    ignored_keep_mode: $localize`El borrado no se aplica: el Job conserva los borrados`,
    ignored_conflicts_with_file: $localize`El borrado no se aplica: el fichero se ha vuelto a enviar`,
    file_changing: $localize`El fichero cambiaba mientras se copiaba`,
    hash_mismatch: $localize`El contenido recibido no coincide con el anunciado`,
    quota_exceeded: $localize`Sin cuota suficiente`,
    size_mismatch: $localize`El tamaño recibido no coincide con el anunciado`,
    device_not_active: $localize`El Dispositivo no está activo`,
    finalize_timeout: $localize`El servidor tardó demasiado en guardarlo`,
    blob_unavailable: $localize`El contenido no está disponible en el servidor`,
    storage_busy: $localize`El almacenamiento estaba ocupado`,
    invalid_request: $localize`El equipo envió una petición no válida`,
    grant_expired: $localize`Caducó el permiso de subida`,
    user_cancelled: $localize`Se canceló la subida`,
    server_restored: $localize`El servidor se restauró desde una copia de seguridad`,
    not_uploaded: $localize`No se llegó a subir`,
    client_source_not_found: $localize`No se encontró el origen ${name}:source: en el equipo`,
    client_source_unsupported: $localize`El origen ${name}:source: está en una unidad de red y no se puede copiar`,
    client_source_changed: $localize`El origen ${name}:source: ya no es la misma carpeta`,
    client_source_suspicious_empty: $localize`El origen ${name}:source: apareció vacío y no se ha aplicado ningún borrado`,
    client_unreadable: $localize`El equipo no pudo leerlo (sin permiso o con un error de lectura)`,
    client_file_locked: $localize`El fichero estaba bloqueado por otro programa`,
    client_file_changing: $localize`El fichero cambiaba mientras el equipo lo leía`,
    client_symlink_skipped: $localize`Enlace simbólico omitido`,
    client_cloud_placeholder_skipped: $localize`Fichero que solo está en otra nube, omitido`,
    client_invalid_name: $localize`El equipo tiene un nombre que no se puede copiar`,
    client_path_too_long: $localize`La ruta es demasiado larga`,
    client_too_large: $localize`El fichero es demasiado grande`,
    client_name_conflict: $localize`Otro fichero con el mismo nombre (solo cambian mayúsculas o acentos) ya está copiado`,
    client_source_access_lost: $localize`Se perdió el acceso al origen ${name}:source:`,
  };
}

/** What to do about a `client_*` code of the agent (agente-pc.md 4.10, pwa.md section 14); null for the others. */
export function issueHelp(code: string): string | null {
  const help: Readonly<Record<string, string>> = {
    client_source_not_found: $localize`Comprueba que la carpeta sigue existiendo y, si está en un disco extraíble, que está conectado.`,
    client_source_unsupported: $localize`Las unidades de red no se copian en esta versión: elige una carpeta de un disco del equipo.`,
    client_source_changed: $localize`La carpeta del origen ya no es la de la copia anterior. Comprueba que el disco es el correcto o revisa la ruta del origen en el Job.`,
    client_source_suspicious_empty: $localize`El agente no envía esos borrados por si el disco o la carpeta no estaban disponibles. Si la has vaciado a propósito, envía los ficheros a la papelera desde el explorador.`,
    client_unreadable: $localize`Comprueba que tu usuario del equipo tiene permiso de lectura y que el disco no da errores.`,
    client_file_locked: $localize`Cierra el programa que lo tiene abierto: se copiará en la siguiente Ejecución.`,
    client_file_changing: $localize`Se copiará en una Ejecución en la que no esté cambiando.`,
    client_symlink_skipped: $localize`Los enlaces simbólicos no se siguen: añade como origen la carpeta de destino si quieres copiarla.`,
    client_cloud_placeholder_skipped: $localize`El fichero solo está en la nube: márcalo para tenerlo siempre en este equipo si quieres copiarlo.`,
    client_invalid_name: $localize`Cambia el nombre en el equipo para que se pueda copiar.`,
    client_path_too_long: $localize`Acorta la ruta o los nombres de las carpetas en el equipo.`,
    client_too_large: $localize`El fichero supera el tamaño máximo que admite el servidor por fichero.`,
    client_name_conflict: $localize`Cambia el nombre de uno de los dos en el equipo.`,
    client_source_access_lost: $localize`La app perdió el permiso sobre este origen: vuelve a elegir la carpeta o concede el acceso desde «Este móvil». No se ha borrado nada. En «Cámara y galería», puede faltar el permiso de ubicación de las fotos.`,
  };
  return Object.hasOwn(help, code) ? help[code] : null;
}

export function endReasonText(reason: string): string {
  return Object.hasOwn(END_REASONS, reason) ? END_REASONS[reason] : $localize`motivo no reconocido (${reason}:code:)`;
}

/** Text of an incidence of a Run; `source` is the name of the origin of the Job. */
export function issueText(code: string, source: string): string {
  const texts = incidents(source);
  return Object.hasOwn(texts, code) ? texts[code] : $localize`Incidencia no reconocida (${code}:code:)`;
}
