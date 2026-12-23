/** State of an Ejecución, as Copias and Salud name it. */
const RUN_STATES: Readonly<Record<string, string>> = {
  planning: $localize`Preparando`,
  uploading: $localize`Subiendo`,
  completed: $localize`Completada`,
  completed_with_errors: $localize`Completada con errores`,
  failed: $localize`Fallida`,
  cancelled: $localize`Cancelada`,
  abandoned: $localize`Abandonada`,
};

export const runStateLabel = (state: string): string => RUN_STATES[state] ?? $localize`Estado desconocido`;
