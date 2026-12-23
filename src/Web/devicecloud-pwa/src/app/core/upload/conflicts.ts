/** Name conflicts of an upload (pwa.md section 5.1). */
export type ConflictStatus = 'file' | 'folder' | 'blocked' | 'exists_hidden';
export type Decision = 'addVersion' | 'keepBoth' | 'skip';
export type NamePolicy = 'FailIfExists' | 'AddVersion' | 'CreateWithSuffix';

// Under `blocked` the server cannot create the file with any policy: a folder of the path is a file.
const OPTIONS: Readonly<Record<ConflictStatus, readonly Decision[]>> = {
  file: ['addVersion', 'keepBoth', 'skip'],
  folder: ['keepBoth', 'skip'],
  exists_hidden: ['keepBoth', 'skip'],
  blocked: ['skip'],
};

/** What can be done, by what `path-lookup` found; the first one is the default. */
export function optionsFor(status: ConflictStatus): readonly Decision[] {
  return OPTIONS[status];
}

/** How an accepted decision is registered. */
export function policyOf(decision: 'addVersion' | 'keepBoth'): NamePolicy {
  return decision === 'addVersion' ? 'AddVersion' : 'CreateWithSuffix';
}

/** Gives `all` to every conflict not yet decided that admits it. */
export function applyToAll(statuses: readonly ConflictStatus[], decisions: Map<number, Decision>, all: Decision): void {
  statuses.forEach((status, i) => {
    if (!decisions.has(i) && optionsFor(status).includes(all)) decisions.set(i, all);
  });
}
