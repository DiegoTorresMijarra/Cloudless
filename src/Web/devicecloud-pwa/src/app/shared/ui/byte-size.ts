export const SIZE_UNITS = ['MB', 'GB', 'TB'] as const;
export type SizeUnit = (typeof SIZE_UNITS)[number];

/** Bytes of a typed size; `null` for an empty field (no limit), `undefined` when it is not a size. */
export function toBytes(text: string, unit: SizeUnit): number | null | undefined {
  void text;
  void unit;
  return undefined;
}

/** Value and unit that show `bytes` in a size field. */
export function splitBytes(bytes: number): { value: string; unit: SizeUnit } {
  void bytes;
  return { value: '', unit: 'GB' };
}
