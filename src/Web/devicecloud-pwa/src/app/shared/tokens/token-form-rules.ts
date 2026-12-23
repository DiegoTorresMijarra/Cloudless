import { TOKEN_ACTIONS, TokenKind } from '../../shared/api/token-api';

/**
 * Longest expiry the form offers, in days: the default of `ApiTokenMaxLifetime` (identity.md section 8). The server is the
 * one that applies its configured value; a lower one is reported as `expiration_too_long` **(decisión local)**.
 */
export const TOKEN_MAX_DAYS = 365;
/** Expiry proposed by the form. */
export const TOKEN_DEFAULT_DAYS = 30;
/** `Token.MaxNameLength` of the server. */
export const TOKEN_NAME_MAX = 100;

export const TOKEN_KIND_LABELS: Readonly<Record<TokenKind, string>> = {
  api_key: 'API key',
  ai: $localize`Token de IA`,
};

export const TOKEN_ACTION_LABELS: Readonly<Record<string, string>> = {
  read: $localize`Leer`,
  write: $localize`Escribir`,
  delete: $localize`Borrar`,
  restore: $localize`Restaurar`,
  move: $localize`Mover`,
  history: $localize`Ver versiones`,
  'backup.manage': $localize`Gestionar los backups`,
};

export interface TokenFormValue {
  readonly name: string;
  readonly kind: TokenKind;
  readonly actions: readonly string[];
  /** Node ids as typed: by lines, spaces or commas (the Node picker arrives with the explorer, E5). */
  readonly nodeIds: string;
  /** `yyyy-mm-dd` of a date input. */
  readonly expiresOn: string;
}

export interface TokenFormErrors {
  name?: string;
  actions?: string;
  nodeIds?: string;
  expiresOn?: string;
}

const NODE_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const DAY_MS = 86_400_000;

export function parseNodeIds(text: string): string[] {
  return [...new Set(text.split(/[\s,;]+/).filter((id) => id !== ''))];
}

export function validateTokenForm(value: TokenFormValue, now: Date): TokenFormErrors {
  const errors: TokenFormErrors = {};

  const name = value.name.trim();
  if (name === '') errors.name = $localize`Escribe un nombre para el Token`;
  else if (name.length > TOKEN_NAME_MAX) errors.name = $localize`El nombre puede tener como mucho ${TOKEN_NAME_MAX} caracteres`;

  const notAllowed = value.actions.find((a) => !(TOKEN_ACTIONS as readonly string[]).includes(a));
  if (value.actions.length === 0) errors.actions = $localize`Elige al menos una acción`;
  else if (notAllowed !== undefined) errors.actions = $localize`La acción «${notAllowed}» no se puede dar a un Token`;

  const nodeIds = parseNodeIds(value.nodeIds);
  const malformed = nodeIds.find((id) => !NODE_ID.test(id));
  if (nodeIds.length === 0) errors.nodeIds = $localize`Escribe al menos un identificador de Nodo`;
  else if (malformed !== undefined) errors.nodeIds = $localize`Este identificador de Nodo no es válido: ${malformed}`;

  const days = daysUntil(value.expiresOn, now);
  if (value.expiresOn === '' || days === null) errors.expiresOn = $localize`Elige la fecha de caducidad`;
  else if (days < 1) errors.expiresOn = $localize`La caducidad tiene que ser posterior a hoy`;
  else if (days > TOKEN_MAX_DAYS) errors.expiresOn = $localize`La caducidad puede ser como mucho dentro de ${TOKEN_MAX_DAYS} días`;

  return errors;
}

/** Local `yyyy-mm-dd` of the day that is `days` after `now`. */
export function dateAfter(now: Date, days: number): string {
  const day = new Date(now.getFullYear(), now.getMonth(), now.getDate() + days);
  return `${day.getFullYear()}-${String(day.getMonth() + 1).padStart(2, '0')}-${String(day.getDate()).padStart(2, '0')}`;
}

/**
 * The expiry sent to the server: `now` plus the whole days up to the chosen date. Using whole days of 24 h (not the end of
 * that day) keeps the longest choice within `ApiTokenMaxLifetime`.
 */
export function expiresAtOf(expiresOn: string, now: Date): string {
  const days = daysUntil(expiresOn, now) ?? 0;
  return new Date(now.getTime() + days * DAY_MS).toISOString();
}

/** Calendar days from today (local) to a `yyyy-mm-dd`, or null if it is not a date. */
function daysUntil(expiresOn: string, now: Date): number | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(expiresOn);
  if (!match) return null;
  const chosen = Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3]));
  if (Number.isNaN(chosen)) return null;
  const today = Date.UTC(now.getFullYear(), now.getMonth(), now.getDate());
  return Math.round((chosen - today) / DAY_MS);
}
