export type UsageLevel = 'none' | 'ok' | 'warning' | 'full';

export interface UsageView {
  /** Whole percent of the quota that is used; null without a quota. It can exceed 100 after lowering a quota. */
  readonly percent: number | null;
  /** The same, counting what is reserved by Runs in progress. */
  readonly committedPercent: number | null;
  readonly level: UsageLevel;
}

/**
 * Computed here and not taken from the server: its `percent` is capped at 100 and has no reserved figure. The level
 * follows the used bytes only, as the thresholds of the server do (storage.md).
 */
export function usageView(usedBytes: number, reservedBytes: number, quotaBytes: number | null): UsageView {
  if (quotaBytes === null) return { percent: null, committedPercent: null, level: 'none' };
  // Rounded down so 79,9 % does not read as the 80 % warning. A quota of zero is full as soon as anything is in it.
  const share = (bytes: number) => (quotaBytes === 0 ? (bytes === 0 ? 0 : 100) : Math.floor((bytes * 100) / quotaBytes));
  const percent = share(usedBytes);
  const level = percent >= 100 ? 'full' : percent >= 80 ? 'warning' : 'ok';
  return { percent, committedPercent: share(usedBytes + reservedBytes), level };
}
