/** Name conflicts of an upload (pwa.md section 5.1). */
export type ConflictStatus = 'file' | 'folder' | 'blocked' | 'exists_hidden';
export type Decision = 'addVersion' | 'keepBoth' | 'skip';
export type NamePolicy = 'FailIfExists' | 'AddVersion' | 'CreateWithSuffix';

/** What can be done, by what `path-lookup` found; the first one is the default. */
export function optionsFor(_status: ConflictStatus): readonly Decision[] {
  return [];
}

/** How an accepted decision is registered. */
export function policyOf(_decision: 'addVersion' | 'keepBoth'): NamePolicy {
  return 'FailIfExists';
}

/** Gives `all` to every conflict not yet decided that admits it. */
export function applyToAll(_statuses: readonly ConflictStatus[], _decisions: Map<number, Decision>, _all: Decision): void {}
