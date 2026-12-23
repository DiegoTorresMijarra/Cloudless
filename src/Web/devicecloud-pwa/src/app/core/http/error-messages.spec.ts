import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { toApiError } from './api-error';
import { describeError } from './error-messages';

function problem(status: number, body: unknown, headers?: Record<string, string>): HttpErrorResponse {
  return new HttpErrorResponse({ status, error: body, headers: new HttpHeaders(headers ?? {}) });
}

describe('toApiError', () => {
  it('keeps the extension fields aceCount and viaUserId only when present (issue 0095)', () => {
    expect(toApiError(problem(409, { code: 'confirmation_required', aceCount: 3 }))).toEqual({
      status: 409,
      code: 'confirmation_required',
      reasons: [],
      retryAfterSeconds: null,
      aceCount: 3,
    });
    expect(toApiError(problem(409, { code: 'space_reachable_via_user', viaUserId: 'u1' })).viaUserId).toBe('u1');
  });

  it('reads code and reasons from a Problem Details body', () => {
    const error = toApiError(
      problem(400, { title: 'x', status: 400, code: 'password_policy_violation', reasons: ['too_short', 'common_password'] }),
    );
    expect(error).toEqual({
      status: 400,
      code: 'password_policy_violation',
      reasons: ['too_short', 'common_password'],
      retryAfterSeconds: null,
    });
  });

  it('reads Retry-After from a 429', () => {
    const error = toApiError(problem(429, { code: 'rate_limited' }, { 'Retry-After': '42' }));
    expect(error.code).toBe('rate_limited');
    expect(error.retryAfterSeconds).toBe(42);
  });

  it('parses a Problem Details body that arrives as text', () => {
    const error = toApiError(problem(403, JSON.stringify({ code: 'installation_code_invalid' })));
    expect(error.code).toBe('installation_code_invalid');
  });

  it('ignores reasons that are not strings and bodies without a code', () => {
    expect(toApiError(problem(400, { reasons: [1, 'too_long'] }))).toEqual({
      status: 400,
      code: null,
      reasons: ['too_long'],
      retryAfterSeconds: null,
    });
  });

  it('treats status 0 as no connection', () => {
    expect(toApiError(problem(0, null)).status).toBe(0);
  });

  it('maps a non HTTP error to status 0', () => {
    expect(toApiError(new Error('boom'))).toEqual({ status: 0, code: null, reasons: [], retryAfterSeconds: null });
  });
});

describe('describeError', () => {
  const base = { status: 400, reasons: [] as string[], retryAfterSeconds: null };

  it.each([
    ['installation_code_invalid', 'El código de instalación no es válido'],
    ['invalid_credentials', 'Usuario o contraseña incorrectos'],
    ['invitation_invalid', 'El enlace no es válido o ha caducado'],
    ['invalid_current_password', 'La contraseña actual no es correcta'],
    ['setup_already_completed', 'La instalación ya está configurada'],
  ])('maps %s to its Spanish message', (code, text) => {
    expect(describeError({ ...base, code }).text).toBe(text);
  });

  it.each([
    ['last_superadmin', 'Debe quedar al menos un superadmin activo'],
    ['cannot_change_own_role', 'No puedes cambiar tu propio rol'],
    ['cannot_deactivate_self', 'No puedes desactivar tu propia cuenta'],
    ['username_taken', 'Ese nombre de usuario ya existe'],
    ['role_not_assignable', 'No puedes asignar ese rol'],
    ['user_not_manageable', 'No puedes gestionar esta cuenta'],
    ['user_not_found', 'El usuario no existe'],
    ['user_not_pending', 'La cuenta ya no está pendiente de activación'],
    ['user_not_deactivated', 'La cuenta no está desactivada'],
    ['invalid_role', 'El rol no es válido'],
    ['invalid_status', 'El estado no es válido'],
  ])('maps the user administration code %s (issue 0036)', (code, text) => {
    expect(describeError({ ...base, status: 409, code }).text).toBe(text);
  });

  it.each([
    ['device_not_found', 'El Dispositivo no existe'],
    ['device_not_relink_required', 'El Dispositivo ya no está pendiente de revincular'],
    ['device_already_revoked', 'El Dispositivo ya está revocado'],
    ['device_not_active', 'El Dispositivo ya no está activo'],
    ['invalid_device_name', 'El nombre del Dispositivo debe tener entre 1 y 64 caracteres, sin caracteres de control'],
    ['forbidden_scope_action', 'Un Token no puede tener las acciones share, admin ni token.issue'],
    ['invalid_scope', 'El alcance no es válido: revisa los identificadores de Nodo y las acciones'],
    ['invalid_token_kind', 'El tipo de Token no es válido'],
    ['invalid_token_name', 'El nombre del Token no es válido'],
    ['expiration_required', 'La caducidad es obligatoria y tiene que ser posterior a ahora'],
    ['expiration_too_long', 'La caducidad supera el máximo que permite el servidor'],
    ['token_not_found', 'El Token no existe'],
    ['token_already_revoked', 'El Token ya está revocado'],
  ])('maps the Device and Token code %s (issue 0037)', (code, text) => {
    expect(describeError({ ...base, code }).text).toBe(text);
  });

  it.each([
    ['group_not_manageable', 'No puedes gestionar este grupo'],
    ['group_name_taken', 'Ya existe un grupo con ese nombre'],
    ['confirmation_required', 'Hay que confirmar la operación'],
    ['not_an_admin', 'Esa cuenta no es un admin'],
    ['target_not_assignable', 'Ese destino no se puede asignar a un admin'],
    ['cannot_add_self', 'No puedes añadirte a ti mismo a un grupo'],
    ['cannot_remove_self', 'No puedes quitarte a ti mismo de un grupo'],
    ['group_not_found', 'El grupo no existe'],
    ['invalid_group_name', 'El nombre del grupo no es válido'],
    ['space_not_found', 'El Espacio no existe'],
    ['space_deleting', 'El Espacio se está eliminando'],
    ['assignment_not_found', 'La asignación ya no existe'],
    ['superadmin_required', 'Solo un superadmin puede hacer esto'],
  ])('maps the group and assignment code %s (issue 0095)', (code, text) => {
    expect(describeError({ ...base, status: 409, code }).text).toBe(text);
  });

  it('names the owner in space_reachable_via_user, with the id as fallback', () => {
    const error = { ...base, status: 409, code: 'space_reachable_via_user', viaUserId: 'u9' };
    expect(describeError(error, { viaUserName: 'lucia' }).text).toBe(
      'Este admin sigue llegando a este Espacio porque tiene asignado a su propietario, lucia. Quita primero esa asignación',
    );
    expect(describeError(error).text).toBe(
      'Este admin sigue llegando a este Espacio porque tiene asignado a su propietario, u9. Quita primero esa asignación',
    );
  });

  it('lists every password policy reason in Spanish', () => {
    const message = describeError({
      ...base,
      code: 'password_policy_violation',
      reasons: ['too_short', 'too_long', 'contains_control_characters', 'common_password', 'contains_username'],
    });
    expect(message.text).toBe('La contraseña no cumple la política');
    expect(message.details).toEqual([
      'Debe tener al menos 12 caracteres.',
      'Debe tener como mucho 128 caracteres.',
      'No puede contener caracteres de control.',
      'Es una contraseña demasiado común.',
      'No puede contener tu nombre de usuario.',
    ]);
  });

  it('shows an unknown reason by its code', () => {
    const message = describeError({ ...base, code: 'password_policy_violation', reasons: ['new_rule'] });
    expect(message.details).toEqual(['No cumple la regla «new_rule».']);
  });

  it('includes the wait time of a 429', () => {
    const message = describeError({ status: 429, code: 'rate_limited', reasons: [], retryAfterSeconds: 30 });
    expect(message.text).toBe('Demasiados intentos. Vuelve a intentarlo dentro de 30 segundos.');
  });

  it('uses the generic message for a 429 without Retry-After', () => {
    const message = describeError({ status: 429, code: 'rate_limited', reasons: [], retryAfterSeconds: null });
    expect(message.text).toBe('Demasiados intentos. Espera un momento y vuelve a intentarlo.');
  });

  it('reports a missing connection', () => {
    expect(describeError({ status: 0, code: null, reasons: [], retryAfterSeconds: null }).text).toBe(
      'No se puede conectar con el servidor',
    );
  });

  it('shows an unknown code in the generic message (pwa.md section 6)', () => {
    expect(describeError({ ...base, code: 'brand_new_code' }).text).toBe('Algo ha fallado (brand_new_code)');
  });

  it('shows the status when there is no code', () => {
    expect(describeError({ ...base, status: 500, code: null }).text).toBe('Algo ha fallado (500)');
  });
});

describe('describeError without answer of the server (issue 0153)', () => {
  it('treats the empty 504 of the service worker as no connection', () => {
    expect(describeError(toApiError(new HttpErrorResponse({ status: 504 }))).text).toBe('No se puede conectar con el servidor');
  });
});
