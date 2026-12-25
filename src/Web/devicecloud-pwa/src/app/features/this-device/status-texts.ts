import { JobStatus, MissingPermission, SourceStatus, StatusNotice } from '../../shared/native/bridge';

/** The words of «Este móvil» for the values of `getDeviceStatus()` (app-android.md sections 7.4 and 9). */

export function phaseText(phase: string): string {
  switch (phase) {
    case 'scanning':
      return $localize`buscando cambios`;
    case 'planning':
    case 'closing':
      return $localize`preparando`;
    case 'uploading':
      return $localize`subiendo`;
    case 'completing':
      return $localize`terminando`;
    case 'done':
      return $localize`terminada`;
    case 'failed':
      return $localize`fallida`;
    case 'cancelled':
      return $localize`cancelada`;
    default:
      return $localize`en curso`;
  }
}

export const isTerminalPhase = (phase: string): boolean => phase === 'done' || phase === 'failed' || phase === 'cancelled';

function permissionText(permission: MissingPermission): string {
  switch (permission) {
    case 'media':
      return $localize`Falta el permiso para ver las fotos y los vídeos.`;
    case 'media_partial':
      return $localize`Solo se ha dado acceso a algunas fotos y vídeos: las demás no se copian.`;
    case 'media_location':
      return $localize`Falta el permiso de ubicación de las fotos: sin él, Android no deja leer los originales y «Cámara y galería» no se copia.`;
    case 'all_files':
      return $localize`Falta el permiso de acceso a todos los archivos.`;
    case 'folder_access':
      return $localize`Se perdió el acceso a la carpeta: hay que volver a elegirla.`;
    default:
      return $localize`Falta un permiso.`;
  }
}

function probeText(probe: string): string | null {
  switch (probe) {
    case 'ok':
      return null;
    case 'notFound':
      return $localize`no se encontró`;
    case 'unsupported':
      return $localize`no se puede copiar (unidad o proveedor no admitido)`;
    case 'changed':
      return $localize`ya no es la misma carpeta`;
    case 'suspiciousEmpty':
      return $localize`apareció vacío: no se aplica ningún borrado`;
    default:
      return $localize`no se pudo leer`;
  }
}

export interface SourceView {
  readonly summary: string;
  readonly permissions: readonly string[];
}

export function sourceView(source: SourceStatus): SourceView {
  const problems: string[] = [];
  const probe = probeText(source.probe ?? 'ok');
  if (probe) problems.push(probe);
  if (source.access === 'lost') problems.push($localize`sin acceso`);
  if (source.access === 'partial') problems.push($localize`acceso parcial`);
  const permissions = [...new Set(source.missingPermissions.map(permissionText))];
  const summary = problems.join(', ') || (permissions.length ? $localize`faltan permisos` : $localize`correcto`);
  return { summary: `«${source.name}»: ${summary}`, permissions };
}

export interface NoticeView {
  readonly severity: StatusNotice['severity'];
  readonly text: string;
}

/** A notice in words; the key itself is never shown. `jobs` gives the names behind the ids. */
export function noticeView(notice: StatusNotice, jobs: readonly JobStatus[]): NoticeView {
  const [kind, jobId, ...rest] = notice.key.split(':');
  const job = jobs.find((candidate) => candidate.jobId === jobId)?.name;
  return { severity: notice.severity, text: noticeText(kind, job, rest.join(':')) };
}

function noticeText(kind: string, job: string | undefined, source: string): string {
  switch (kind) {
    case 'updateAvailable':
      return $localize`Hay una versión nueva de la app: la tienes más abajo, en «Versión de la app».`;
    case 'protocolUnsupported':
      return $localize`Esta versión de la app no es compatible con el servidor: actualiza la app.`;
    case 'clockSkew':
      return $localize`El reloj del móvil está desajustado: revisa la fecha y la hora en los ajustes de Android.`;
    case 'credential_not_persisted':
      return $localize`No se pudo guardar la credencial: libera espacio en el móvil.`;
    case 'source_suspicious_empty':
      return job === undefined
        ? $localize`El origen «${source}:source:» apareció vacío: no se ha aplicado ningún borrado.`
        : $localize`En «${job}:job:», el origen «${source}:source:» apareció vacío: no se ha aplicado ningún borrado.`;
    case 'quota_exceeded':
      return job === undefined
        ? $localize`Una copia no cabe: no hay cuota suficiente en el destino.`
        : $localize`La copia «${job}:job:» no cabe: no hay cuota suficiente en el destino.`;
    default:
      return $localize`Hay un aviso de la copia que no se puede mostrar aquí.`;
  }
}
