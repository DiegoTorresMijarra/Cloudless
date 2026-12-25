import { endReasonText, issueHelp, issueText } from './run-labels';
import { runStateLabel } from '../../shared/ui/run-state';

const END_REASONS = [
  'quota_exceeded', 'space_deleting', 'device_relink_required', 'agent_reported_failure', 'user_stopped', 'cancelled_by_superadmin',
  'job_deleted', 'device_revoked', 'user_deactivated', 'inactive', 'max_duration', 'reservation_released', 'server_restored',
];

const INCIDENTS = [
  'invalid_path', 'invalid_name', 'unknown_source', 'duplicate_entry', 'name_conflict', 'invalid_size', 'invalid_mtime', 'invalid_hash',
  'max_depth_exceeded', 'future_mtime', 'node_in_trash', 'denied', 'not_a_file', 'outside_source', 'ignored_keep_mode',
  'ignored_conflicts_with_file', 'file_changing', 'hash_mismatch', 'quota_exceeded', 'size_mismatch', 'device_not_active',
  'finalize_timeout', 'blob_unavailable', 'storage_busy', 'invalid_request', 'grant_expired', 'user_cancelled', 'server_restored',
  'not_uploaded', 'client_source_not_found', 'client_source_unsupported', 'client_source_changed', 'client_source_suspicious_empty',
  'client_unreadable', 'client_file_locked', 'client_file_changing', 'client_symlink_skipped', 'client_cloud_placeholder_skipped',
  'client_invalid_name', 'client_path_too_long', 'client_too_large', 'client_source_access_lost',
  'client_name_conflict',
];

describe('Texts of a Run (issue 0170)', () => {
  it('translates every state', () => {
    expect((['planning', 'uploading', 'completed', 'completed_with_errors', 'failed', 'cancelled', 'abandoned'] as const).map(runStateLabel)).toEqual([
      'Preparando', 'Subiendo', 'Completada', 'Completada con errores', 'Fallida', 'Cancelada', 'Abandonada',
    ]);
  });

  it('translates every endReason, and an unknown one with a generic text', () => {
    const texts = END_REASONS.map(endReasonText);
    expect(texts.filter((t, i) => !t || t.includes(END_REASONS[i]) || t.startsWith('motivo no reconocido'))).toEqual([]);
    expect(new Set(texts).size).toBe(END_REASONS.length);
    expect(endReasonText('cancelled_by_superadmin')).toBe('cancelada por el superadmin');
    expect(endReasonText('something_new')).toBe('motivo no reconocido (something_new)');
  });

  it('translates every incidence, and an unknown one with its code', () => {
    const texts = INCIDENTS.map((code) => issueText(code, 'Docs'));
    expect(texts.filter((t) => !t || t.startsWith('Incidencia no reconocida'))).toEqual([]);
    expect(issueText('client_source_not_found', 'Docs')).toBe('No se encontró el origen «Docs» en el equipo');
    expect(issueText('brand_new', 'Docs')).toBe('Incidencia no reconocida (brand_new)');
  });

  it('explains what to do about every code of the agent, and nothing about the others', () => {
    const client = INCIDENTS.filter((code) => code.startsWith('client_'));
    expect(client.filter((code) => !issueHelp(code))).toEqual([]);
    expect(issueHelp('client_source_suspicious_empty')).toContain('envía los ficheros a la papelera desde el explorador');
    expect(issueHelp('client_source_unsupported')).toBe('Las unidades de red no se copian en esta versión: elige una carpeta de un disco del equipo.');
    expect(issueHelp('name_conflict')).toBeNull();
    expect(issueHelp('client_name_conflict')).toBe('Cambia el nombre de uno de los dos en el equipo.');
    expect(issueHelp('toString')).toBeNull();
  });

  it('does not take a name of Object.prototype for a known code', () => {
    expect(issueText('constructor', 'Docs')).toBe('Incidencia no reconocida (constructor)');
    expect(endReasonText('toString')).toBe('motivo no reconocido (toString)');
  });

  it('names no origin when the counters by code have none', () => {
    expect(issueText('client_source_not_found', '')).toBe('No se encontró el origen del Job en el equipo');
  });

  it('says that the app lost the permission, that nothing was deleted, and where to grant it again (issue 0253)', () => {
    const help = issueHelp('client_source_access_lost')!;
    expect(help).toContain(
      'La app perdió el permiso sobre este origen: vuelve a elegir la carpeta o concede el acceso desde «Este móvil». No se ha borrado nada',
    );
    expect(help).toContain('En «Cámara y galería», puede faltar el permiso de ubicación de las fotos');
  });
});
