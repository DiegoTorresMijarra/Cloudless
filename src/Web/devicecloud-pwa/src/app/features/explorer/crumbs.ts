import { NodeDetail, PathSegment } from '../../shared/api/node-api';
import { Crumb } from '../../shared/ui/breadcrumbs';

/** Breadcrumbs of a node: hidden ancestors are «…» without link, the node itself is the current page. */
export function crumbs(path: readonly PathSegment[]): Crumb[] {
  return path.map((segment, i) => {
    if (segment.hidden) return { label: '…' };
    return i === path.length - 1 ? { label: segment.name } : { label: segment.name, link: ['/files', segment.id] };
  });
}

/**
 * The root of an Espacio has no ancestors, not even hidden ones. `parentId` does not tell: it is also
 * null when the parent cannot be read (storage.md 12.2).
 */
export const isSpaceRoot = (node: Pick<NodeDetail, 'path'> | null | undefined): boolean => node?.path.length === 1;
