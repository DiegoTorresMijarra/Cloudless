export const SIZE_UNITS = ['MB', 'GB', 'TB'] as const;
export type SizeUnit = (typeof SIZE_UNITS)[number];

/** Units of 1024, as `formatBytes` shows them. */
const FACTORS: Readonly<Record<SizeUnit, number>> = { MB: 1024 ** 2, GB: 1024 ** 3, TB: 1024 ** 4 };

/** Bytes of a typed size; `null` for an empty field (no limit), `undefined` when it is not a size. */
export function toBytes(text: string, unit: SizeUnit): number | null | undefined {
  const trimmed = text.trim();
  if (trimmed === '') return null;
  // A dot before exactly three digits reads as a thousands separator in Spanish: guessing would save a thousandth.
  if (!/^\d+([.,]\d+)?$/.test(trimmed) || /\.\d{3}$/.test(trimmed)) return undefined;
  const bytes = Math.round(Number(trimmed.replace(',', '.')) * FACTORS[unit]);
  return Number.isSafeInteger(bytes) ? bytes : undefined;
}

/** Value and unit that show `bytes` in a size field. Rounded: a field that is not edited must keep the original bytes. */
export function splitBytes(bytes: number): { value: string; unit: SizeUnit } {
  const unit = [...SIZE_UNITS].reverse().find((u) => bytes >= FACTORS[u]) ?? 'MB';
  return { value: String(Math.round((bytes / FACTORS[unit]) * 100) / 100).replace('.', ','), unit };
}

/** What a quota field shows for the current quota; empty without one. */
export function quotaFieldValue(bytes: number | null): { value: string; unit: SizeUnit } {
  return bytes === null ? { value: '', unit: 'GB' } : splitBytes(bytes);
}

/**
 * Bytes of a quota field: `null` removes the quota, `undefined` is not a size. The field shows a rounded value, so an
 * untouched one gives back the exact bytes of `original`.
 */
export function readQuota(value: string, unit: SizeUnit, original: number | null): number | null | undefined {
  const shown = quotaFieldValue(original);
  return value === shown.value && unit === shown.unit ? original : toBytes(value, unit);
}
