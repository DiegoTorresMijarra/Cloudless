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

export function endReasonText(reason: string): string {
  return Object.hasOwn(END_REASONS, reason) ? END_REASONS[reason] : $localize`motivo no reconocido (${reason}:code:)`;
}
