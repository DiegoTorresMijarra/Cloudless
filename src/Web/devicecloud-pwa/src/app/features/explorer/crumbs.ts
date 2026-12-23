import { PathSegment } from '../../shared/api/node-api';
import { Crumb } from '../../shared/ui/breadcrumbs';

/** Breadcrumbs of a node: hidden ancestors are «…» without link, the node itself is the current page. */
export function crumbs(path: readonly PathSegment[]): Crumb[] {
  return path.map((segment, i) => {
    if (segment.hidden) return { label: '…' };
    return i === path.length - 1 ? { label: segment.name } : { label: segment.name, link: ['/files', segment.id] };
  });
}
