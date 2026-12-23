import { SettingKind, ValueSchema } from '../../../shared/api/settings-api';

/** What the controls of a value hold while it is edited. `none` is the «Sin límite» of a nullable value. */
export interface Draft {
  readonly none: boolean;
  readonly text: string;
  readonly unit: string;
  readonly checked: boolean;
}

export type Parsed = { readonly ok: true; readonly value: unknown } | { readonly ok: false; readonly error: string };

export interface Unit {
  readonly id: string;
  readonly label: string;
  readonly size: number;
}

export const BYTE_UNITS: readonly Unit[] = ['B', 'KB', 'MB', 'GB', 'TB'].map((id, power) => ({ id, label: id, size: 1024 ** power }));

/** Durations are compared and converted in ticks of 100 ns, the precision of the server, so nothing is rounded. */
const TICKS_PER_SECOND = 10_000_000;

export const DURATION_UNITS: readonly Unit[] = [
  { id: 's', label: $localize`segundos`, size: TICKS_PER_SECOND },
  { id: 'm', label: $localize`minutos`, size: 60 * TICKS_PER_SECOND },
  { id: 'h', label: $localize`horas`, size: 3600 * TICKS_PER_SECOND },
  { id: 'd', label: $localize`días`, size: 86_400 * TICKS_PER_SECOND },
];

const DURATION = /^P(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+(?:\.\d+)?)S)?)?$/;

function ticksOf(iso: unknown): number {
  const match = DURATION.exec(String(iso));
  if (!match) return NaN;
  const [, days = '0', hours = '0', minutes = '0', seconds = '0'] = match;
  return ((Number(days) * 24 + Number(hours)) * 60 + Number(minutes)) * 60 * TICKS_PER_SECOND + Math.round(Number(seconds) * TICKS_PER_SECOND);
}

/** `ticks / TICKS_PER_SECOND` without trailing zeros nor exponent. */
const secondsText = (ticks: number): string => (ticks / TICKS_PER_SECOND).toFixed(7).replace(/\.?0+$/, '');

function isoOf(ticks: number): string {
  const minute = 60 * TICKS_PER_SECOND;
  const days = Math.floor(ticks / (1440 * minute));
  const hours = Math.floor((ticks % (1440 * minute)) / (60 * minute));
  const minutes = Math.floor((ticks % (60 * minute)) / minute);
  const rest = ticks % minute;
  const time = `${hours ? `${hours}H` : ''}${minutes ? `${minutes}M` : ''}${rest ? `${secondsText(rest)}S` : ''}`;
  if (!days && !time) return 'PT0S';
  return `P${days ? `${days}D` : ''}${time ? `T${time}` : ''}`;
}

/** The largest unit that keeps the amount a whole number, or the smallest one. */
function largestUnit(amount: number, units: readonly Unit[]): Unit {
  return [...units].reverse().find((unit) => amount !== 0 && amount % unit.size === 0) ?? units[0];
}

export function toDraft(kind: SettingKind, value: unknown): Draft {
  const base: Draft = { none: value === null, text: '', unit: '', checked: value === true };
  if (kind === 'Bytes') {
    const unit = value === null ? BYTE_UNITS[2] : largestUnit(Number(value), BYTE_UNITS);
    return { ...base, unit: unit.id, text: value === null ? '' : String(Number(value) / unit.size) };
  }
  if (kind === 'Duration') {
    const ticks = value === null ? NaN : ticksOf(value);
    const unit = value === null ? DURATION_UNITS[1] : largestUnit(ticks, DURATION_UNITS);
    const text = value === null ? '' : unit.id === 's' ? secondsText(ticks).replace('.', ',') : String(ticks / unit.size);
    return { ...base, unit: unit.id, text };
  }
  return { ...base, text: value === null || kind === 'Boolean' ? '' : String(value) };
}

/** The value in the units the user reads: `10 GB`, `15 minutos`, `20 %`. */
export function formatValue(kind: SettingKind, value: unknown): string {
  if (value === null || value === undefined) return $localize`Sin límite`;
  switch (kind) {
    case 'Boolean':
      return value ? $localize`Sí` : $localize`No`;
    case 'Percent':
      return `${value} %`;
    case 'Bytes': {
      const draft = toDraft(kind, value);
      return `${draft.text} ${draft.unit}`;
    }
    case 'Duration': {
      const draft = toDraft(kind, value);
      return `${draft.text} ${durationWord(draft.unit, draft.text === '1')}`;
    }
    default:
      return String(value);
  }
}

function durationWord(unit: string, one: boolean): string {
  if (unit === 'd') return one ? $localize`día` : $localize`días`;
  if (unit === 'h') return one ? $localize`hora` : $localize`horas`;
  if (unit === 'm') return one ? $localize`minuto` : $localize`minutos`;
  return one ? $localize`segundo` : $localize`segundos`;
}

const fail = (error: string): Parsed => ({ ok: false, error });

/** Exact number in the base unit of the kind (bytes, ticks, the number itself), or the reason it cannot be read. */
function readAmount(kind: SettingKind, draft: Draft): number | string {
  const text = draft.text.trim();
  if (kind === 'Integer' || kind === 'Percent') {
    const amount = /^-?\d+$/.test(text) ? Number(text) : NaN;
    return Number.isSafeInteger(amount) ? amount : $localize`Escribe un número entero`;
  }
  if (!/^\d+(,\d+)?$/.test(text)) return $localize`Escribe un número; usa la coma para los decimales`;
  const units = kind === 'Bytes' ? BYTE_UNITS : DURATION_UNITS;
  const exact = Number(text.replace(',', '.')) * (units.find((unit) => unit.id === draft.unit) ?? units[0]).size;
  const amount = Math.round(exact);
  if (!Number.isSafeInteger(amount) || Math.abs(exact - amount) > 1e-6) {
    return kind === 'Bytes' ? $localize`El tamaño no da un número entero de bytes` : $localize`La duración tiene demasiados decimales`;
  }
  return amount;
}

/**
 * The value to send for what the controls hold. A draft that was not touched gives back the original value, so a value
 * that is not round loses no precision. The range and `nullable` come from the schema of the server.
 */
export function parseDraft(kind: SettingKind, schema: ValueSchema, draft: Draft, original: unknown): Parsed {
  if (draft.none) return schema.nullable ? { ok: true, value: null } : fail($localize`Este ajuste necesita un valor`);
  if (kind === 'Boolean') return { ok: true, value: draft.checked };
  const untouched = toDraft(kind, original);
  if (original !== null && draft.text === untouched.text && draft.unit === untouched.unit) return { ok: true, value: original };

  const amount = readAmount(kind, draft);
  if (typeof amount === 'string') return fail(amount);

  const bound = (limit: unknown) => (limit === null || limit === undefined ? null : kind === 'Duration' ? ticksOf(limit) : Number(limit));
  const min = bound(schema.min) ?? (kind === 'Percent' ? 0 : null);
  const max = bound(schema.max) ?? (kind === 'Percent' ? 100 : null);
  if ((min !== null && amount < min) || (max !== null && amount > max)) return fail(rangeText(kind, min, max));
  return { ok: true, value: kind === 'Duration' ? isoOf(amount) : amount };
}

function rangeText(kind: SettingKind, min: number | null, max: number | null): string {
  const show = (amount: number) => formatValue(kind, kind === 'Duration' ? isoOf(amount) : amount);
  if (min === null) return $localize`El valor debe ser como máximo ${show(max!)}:max:`;
  if (max === null) return $localize`El valor debe ser como mínimo ${show(min)}:min:`;
  return $localize`El valor debe estar entre ${show(min)}:min: y ${show(max)}:max:`;
}
