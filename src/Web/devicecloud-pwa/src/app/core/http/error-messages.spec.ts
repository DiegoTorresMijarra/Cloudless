import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { toApiError } from './api-error';
import { describeError } from './error-messages';

function problem(status: number, body: unknown, headers?: Record<string, string>): HttpErrorResponse {
  return new HttpErrorResponse({ status, error: body, headers: new HttpHeaders(headers ?? {}) });
}

describe('toApiError', () => {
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
    const message = describeError({ status: 429, code: null, reasons: [], retryAfterSeconds: null });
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
