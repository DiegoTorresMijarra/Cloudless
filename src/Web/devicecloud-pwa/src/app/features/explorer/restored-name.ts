import { NodeKind } from '../../shared/api/node-api';

/** Name proposed to restore next to another with the same one; a file keeps its extension. */
export function restoredName(name: string, kind: NodeKind): string {
  const mark = $localize`(restaurado)`;
  const dot = kind === 'file' ? name.lastIndexOf('.') : -1;
  return dot > 0 ? `${name.slice(0, dot)} ${mark}${name.slice(dot)}` : `${name} ${mark}`;
}
