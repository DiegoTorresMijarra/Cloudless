/** Texts shared by the notice of the Job and the mark in the list of Jobs (issue 0171). */
export function pendingCountText(count: number): string {
  return count === 1
    ? $localize`1 fichero espera tu confirmación para ir a la papelera.`
    : $localize`${count}:count: ficheros esperan tu confirmación para ir a la papelera.`;
}

export function expiryText(date: string): string {
  return $localize`Caduca el ${date}:date:`;
}

export function skippedReasonText(reason: string): string {
  switch (reason) {
    case 'seen_by_later_run':
      return $localize`Una Ejecución posterior volvió a ver el fichero en el Dispositivo`;
    case 'outside_source':
      return $localize`Ya no está en la carpeta de origen`;
    case 'denied':
      return $localize`No tienes permiso para enviarlo a la papelera`;
    case 'not_a_file':
      return $localize`Ya no es un fichero`;
    case 'busy':
      return $localize`El fichero estaba ocupado; sigue en su sitio`;
    default:
      return $localize`Otro motivo (${reason}:reason:)`;
  }
}
