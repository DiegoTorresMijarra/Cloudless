import { ApiError, toApiError } from './api-error';
import { describeBridgeError, describeError } from './error-messages';
import { HttpErrorResponse } from '@angular/common/http';

/** The `code` list of docs/modules/pwa.md section 6. Update both together. */
const DOCUMENTED_CODES = [
  'move_requires_superadmin', 'device_root_cross_space_move', 'move_too_large', 'purge_in_progress', 'space_deleting',
  'search_query_too_short', 'zip_too_large', 'too_many_zip_downloads', 'content_ticket_invalid', 'zip_scan_limit_exceeded',
  'invalid_cursor', 'name_conflict', 'too_many_registered_uploads', 'user_staging_limit', 'staging_full',
  'invalid_client_path', 'invalid_setting_value', 'setting_version_mismatch', 'superadmin_required', 'run_not_manageable',
  'pending_deletion_not_pending', 'notice_not_found', 'approval_version_required', 'invalid_batch',
  'interactive_session_required', 'batch_too_large', 'file_too_large', 'quota_exceeded',
  'invalid_name', 'node_in_trash', 'root_node_immutable', 'node_action_denied', 'invalid_move', 'parent_not_folder',
  'max_depth_exceeded', 'device_root_nesting', 'not_a_folder',
  'invalid_schedule', 'invalid_filter', 'job_name_taken', 'source_name_taken', 'job_limit_reached', 'device_not_active',
  'device_root_in_trash', 'too_many_sources', 'job_disabled',
  'package_not_found', 'session_kind_not_allowed',
  'invalid_bandwidth_limit', 'device_settings_not_manageable',
];

const error = (status: number, code: string | null, extra: Partial<ApiError> = {}): ApiError => ({
  status,
  code,
  reasons: [],
  retryAfterSeconds: null,
  ...extra,
});

const text = (e: ApiError) => describeError(e).text;

describe('error catalog (pwa.md section 6)', () => {
  it.each(DOCUMENTED_CODES)('has a Spanish text for %s', (code) => {
    expect(text(error(400, code))).not.toContain('Algo ha fallado');
  });

  it.each([
    'invalid_server_url',
    'server_not_reachable',
    'server_change_requires_unlink',
    'cancelled_by_user',
    'bridge_unsupported',
    'not_configured',
    'invalid_grant',
    'link_outcome_unknown',
    'network',
    'link_rejected',
    'credential_not_persisted',
    'permission_denied',
    'unsupported_provider',
    'regrant_mismatch',
    'run_in_progress',
    'update_signature_mismatch',
    'update_hash_mismatch',
    'unknown_sources_not_allowed',
  ])('has an own Spanish text for the bridge code %s', (code) => {
    expect(describeBridgeError(code)).not.toBe(describeBridgeError('algo_nuevo'));
  });

  it.each([undefined, {}, { failure: 'signature' }])('says the APK is signed with another key with data %j (issue 0251)', (data) => {
    expect(describeBridgeError('update_signature_mismatch', data)).toBe('El APK descargado no está firmado con la misma clave que esta app: no se instala');
  });

  it.each(['package_name', 'version_code', 'min_sdk', 'unreadable'])('refuses the package without blaming the key with failure %s (issue 0251)', (failure) => {
    expect(describeBridgeError('update_signature_mismatch', { failure })).toBe('Este paquete no es una actualización válida de la app instalada');
  });

  it('does not speak of the server address when another action fails or is cancelled (issue 0246)', () => {
    expect(describeBridgeError('cancelled_by_user')).toBe('Cancelado: no se ha cambiado nada');
    expect(describeBridgeError(null)).toBe('No se pudo completar la operación en el móvil');
  });

  it('asks to revoke from the web when the server could not be told of a rejected link (issue 0246)', () => {
    expect(describeBridgeError('link_rejected', { revoked: true })).toBe('Se canceló: el móvil no hace copias para esa cuenta');
    expect(describeBridgeError('link_rejected', { revoked: false })).toBe(
      'Se canceló: el móvil no hace copias para esa cuenta. El Dispositivo quedó en el servidor: revócalo desde «Dispositivos»',
    );
  });

  it('says that a copy that does not stop blocks the unlink (issue 0246)', () => {
    expect(describeBridgeError('run_in_progress')).toBe('Hay una copia en marcha que no termina de parar. Espera un minuto y vuelve a intentarlo.');
  });

  it('shows the generic text with the code for an unknown code', () => {
    expect(text(error(400, 'algo_nuevo'))).toBe('Algo ha fallado (algo_nuevo)');
  });

  it.each(['node_not_found', 'space_not_found', 'job_not_found', 'run_not_found', 'user_not_found', null])(
    'uses the same text for a 404 %s, whether it does not exist or there is no access',
    (code) => {
      expect(text(error(404, code))).toBe('No existe o no tienes acceso');
    },
  );

  it('asks to review the data after a 412', () => {
    expect(text(error(412, 'precondition_failed'))).toBe('Otra persona lo cambió; revisa los datos');
  });

  it.each([429, 503])('says the server is busy after a %i', (status) => {
    expect(text(error(status, null, { retryAfterSeconds: 7 }))).toBe('El servidor está ocupado; inténtalo en 7 s');
    expect(text(error(status, null))).toBe('El servidor está ocupado; inténtalo en unos segundos');
  });

  it('keeps the own text of a documented code answered with 503', () => {
    expect(text(error(503, 'staging_full'))).not.toContain('ocupado');
  });

  const body = (status: number, value: unknown) => toApiError(new HttpErrorResponse({ status, error: value }));

  it.each([
    [{ scopes: [{ scope: 'user', missingBytes: 2048 }] }, 'No hay espacio en tu cuota: faltan 2 KB'],
    [{ scope: 'space', requiredBytes: 3072, availableBytes: 1024 }, 'No hay espacio en el Espacio: faltan 2 KB'],
    [
      { scopes: [{ scope: 'space', missingBytes: 1024 }, { scope: 'user', missingBytes: 3072 }] },
      'No hay espacio en el Espacio ni en tu cuota: faltan 3 KB',
    ],
    [{}, 'No hay espacio en el Espacio (o en tu cuota)'],
  ])('describes the 507 quota_exceeded body %j', (extra, expected) => {
    expect(text(body(507, { code: 'quota_exceeded', ...extra }))).toBe(expected);
  });

  it('does not say that there is no access when the package is gone', () => {
    expect(text(error(404, 'package_not_found'))).toBe('El paquete ya no está en el servidor: recarga la página');
  });

  it('adds the limits of a 413 as details', () => {
    const message = describeError(body(413, { code: 'zip_too_large', maxFiles: 10000, maxBytes: 1073741824 }));
    expect(message.details).toEqual(['Máximo de ficheros: 10.000.', 'Tamaño máximo: 1 GB.']);
  });

  it.each([
    ['network_path_not_supported', 'Las unidades de red no se pueden copiar en esta versión: elige una carpeta de un disco del equipo'],
    ['invalid_format', 'La ruta no tiene un formato válido'],
  ])('explains invalid_client_path with reason %s', (reason, expected) => {
    expect(text(body(400, { code: 'invalid_client_path', reason }))).toBe(expected);
  });
});
