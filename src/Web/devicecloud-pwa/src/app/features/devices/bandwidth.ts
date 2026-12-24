/** Upload limit of a Device (issue 0211): the user thinks in Mbit/s, the API in bytes per second. */
export const BYTES_PER_MBIT = 125_000;
export const PRESETS: readonly number[] = [1, 2, 5, 10, 20, 50];
/** Range the server accepts, in bytes per second (backup.md section 15.1). */
export const MIN_BYTES_PER_SECOND = 65_536;
export const MAX_BYTES_PER_SECOND = 1_073_741_824;

export type ParsedLimit = { readonly bytes: number } | { readonly error: 'format' | 'below' | 'above' };

/** Text typed in «Otro», with a decimal comma or point. */
export function parseMbit(text: string): ParsedLimit {
  return text === '' ? { error: 'format' } : { bytes: 0 };
}

export function mbitText(bytesPerSecond: number): string {
  return `${bytesPerSecond}`;
}
