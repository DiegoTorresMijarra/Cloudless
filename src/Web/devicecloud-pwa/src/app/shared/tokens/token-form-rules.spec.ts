import { TOKEN_ACTIONS } from '../../shared/api/token-api';
import {
  TOKEN_MAX_DAYS,
  TokenFormValue,
  dateAfter,
  expiresAtOf,
  parseNodeIds,
  validateTokenForm,
} from './token-form-rules';

const NODE = '0f8fad5b-d9cb-469f-a165-70867728950e';
const OTHER = '7c9e6679-7425-40de-944b-e07fc1f90ae7';
// 1 December 2026, 10:30 local time.
const now = new Date(2026, 11, 1, 10, 30, 0);

const valid = (over: Partial<TokenFormValue> = {}): TokenFormValue => ({
  name: 'Copias del NAS',
  kind: 'api_key',
  actions: ['read'],
  nodeIds: NODE,
  expiresOn: '2026-12-31',
  ...over,
});

describe('token form rules (issue 0037)', () => {
  it('offers the catalog without share, admin and token.issue', () => {
    expect([...TOKEN_ACTIONS]).toEqual(['read', 'write', 'delete', 'restore', 'move', 'history', 'backup.manage']);
    for (const forbidden of ['share', 'admin', 'token.issue']) expect(TOKEN_ACTIONS).not.toContain(forbidden);
  });

  it('accepts a complete form', () => {
    expect(validateTokenForm(valid(), now)).toEqual({});
  });

  it.each([
    ['', 'Escribe un nombre para el Token'],
    ['   ', 'Escribe un nombre para el Token'],
    ['x'.repeat(101), 'El nombre puede tener como mucho 100 caracteres'],
  ])('rejects the name «%s»', (name, message) => {
    expect(validateTokenForm(valid({ name }), now).name).toBe(message);
  });

  it('requires at least one action', () => {
    expect(validateTokenForm(valid({ actions: [] }), now).actions).toBe('Elige al menos una acción');
  });

  it('rejects an action outside the allowed list (share, admin, token.issue)', () => {
    expect(validateTokenForm(valid({ actions: ['read', 'share'] }), now).actions).toBe('La acción «share» no se puede dar a un Token');
  });

  it('requires at least one well-formed Node id', () => {
    expect(validateTokenForm(valid({ nodeIds: '  \n ' }), now).nodeIds).toBe('Escribe al menos un identificador de Nodo');
    expect(validateTokenForm(valid({ nodeIds: `${NODE}\nno-es-un-id` }), now).nodeIds).toBe(
      'Este identificador de Nodo no es válido: no-es-un-id',
    );
  });

  it('splits Node ids by lines, spaces or commas and removes repeats', () => {
    expect(parseNodeIds(` ${NODE},${OTHER}\n${NODE}  `)).toEqual([NODE, OTHER]);
  });

  it.each([
    ['', 'Elige la fecha de caducidad'],
    ['2026-12-01', 'La caducidad tiene que ser posterior a hoy'],
    ['2026-11-30', 'La caducidad tiene que ser posterior a hoy'],
    ['2027-12-02', `La caducidad puede ser como mucho dentro de ${TOKEN_MAX_DAYS} días`],
  ])('rejects the expiry «%s»', (expiresOn, message) => {
    expect(validateTokenForm(valid({ expiresOn }), now).expiresOn).toBe(message);
  });

  it('accepts the expiry exactly at the maximum', () => {
    expect(validateTokenForm(valid({ expiresOn: dateAfter(now, TOKEN_MAX_DAYS) }), now)).toEqual({});
  });

  it('sends the expiry as whole days from now, so the maximum never goes over the limit of the server', () => {
    expect(dateAfter(now, 30)).toBe('2026-12-31');
    expect(expiresAtOf('2026-12-31', now)).toBe(new Date(now.getTime() + 30 * 86_400_000).toISOString());
  });
});
