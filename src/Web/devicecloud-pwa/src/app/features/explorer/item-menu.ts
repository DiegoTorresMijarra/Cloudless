import { NodeAction, NodeChild } from '../../shared/api/node-api';
import { MenuItem } from '../../shared/ui/menu';

/**
 * Actions of the menu of one item, according to what the caller may do on it. Later issues add theirs
 * here (rename and move 0155, preview and download 0157, ...) and handle the id in `FolderPage.run`.
 */
export function itemMenu(_item: NodeChild, _actions: ReadonlySet<NodeAction>, _online = true): MenuItem[] {
  return [{ id: 'open', label: $localize`Abrir` }];
}
