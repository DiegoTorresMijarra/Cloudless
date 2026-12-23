import { NodeAction, NodeChild } from '../../shared/api/node-api';
import { MenuItem } from '../../shared/ui/menu';

/**
 * Actions of the menu of one item, according to what the caller may do on it. Later issues add theirs
 * here (preview and download 0157, ...) and handle the id in `FolderPage.run`. Changes need a connection.
 */
export function itemMenu(_item: NodeChild, actions: ReadonlySet<NodeAction>, online = true): MenuItem[] {
  const change = (id: string, label: string): MenuItem => ({ id, label, disabled: !online });
  return [
    { id: 'open', label: $localize`Abrir` },
    ...(actions.has('move') ? [change('rename', $localize`Renombrar`), change('move', $localize`Mover a…`)] : []),
    ...(actions.has('delete') ? [change('trash', $localize`Enviar a la papelera`)] : []),
  ];
}
