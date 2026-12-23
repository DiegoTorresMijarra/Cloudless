export type UsageLevel = 'none' | 'ok' | 'warning' | 'full';

export interface UsageView {
  /** Whole percent of the quota that is used; null without a quota. It can exceed 100 after lowering a quota. */
  readonly percent: number | null;
  /** The same, counting what is reserved by Runs in progress. */
  readonly committedPercent: number | null;
  readonly level: UsageLevel;
}

export function usageView(usedBytes: number, reservedBytes: number, quotaBytes: number | null): UsageView {
  return { percent: null, committedPercent: null, level: 'none' };
}
