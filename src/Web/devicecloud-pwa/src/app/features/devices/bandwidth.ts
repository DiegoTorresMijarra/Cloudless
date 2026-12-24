/** Upload limit of a Device (issue 0211): the user thinks in Mbit/s, the API in bytes per second. */
export const BYTES_PER_MBIT = 125_000;
export const PRESETS: readonly number[] = [1, 2, 5, 10, 20, 50];
/** Range the server accepts, in bytes per second (backup.md section 15.1). */
export const MIN_BYTES_PER_SECOND = 65_536;
export const MAX_BYTES_PER_SECOND = 1_073_741_824;

export type ParsedLimit = { readonly bytes: number } | { readonly error: 'format' | 'below' | 'above' };

/** Text typed in «Otro», with a decimal comma or point (no thousands separator). */
export function parseMbit(text: string): ParsedLimit {
  const typed = text.trim();
  if (!/^\d+([.,]\d+)?$/.test(typed)) return { error: 'format' };
  const bytes = Math.round(Number(typed.replace(',', '.')) * BYTES_PER_MBIT);
  if (bytes < MIN_BYTES_PER_SECOND) return { error: 'below' };
  if (bytes > MAX_BYTES_PER_SECOND) return { error: 'above' };
  return { bytes };
}

/** Exact: 125000 only has the factors 2 and 5, so six decimals are enough for any whole number of bytes. */
export function mbitText(bytesPerSecond: number): string {
  return (bytesPerSecond / BYTES_PER_MBIT).toFixed(6).replace(/\.?0+$/, '').replace('.', ',');
}
