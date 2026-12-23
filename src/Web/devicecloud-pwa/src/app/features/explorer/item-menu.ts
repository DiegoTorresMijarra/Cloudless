import { NodeAction, NodeChild } from '../../shared/api/node-api';
import { MenuItem } from '../../shared/ui/menu';

/**
 * Actions of the menu of one item, according to what the caller may do on it. Later issues add theirs
 * here and handle the id in `FolderPage.run`. Changes and downloads need a connection.
 */
export function itemMenu(item: NodeChild, actions: ReadonlySet<NodeAction>, online = true): MenuItem[] {
  const needsServer = (id: string, label: string): MenuItem => ({ id, label, disabled: !online });
  const reads =
    item.kind === 'file'
      ? [needsServer('preview', $localize`Vista previa`), needsServer('download', $localize`Descargar`)]
      : [needsServer('zip', $localize`Descargar como ZIP`)];
  return [
    { id: 'open', label: $localize`Abrir` },
    ...(actions.has('read') ? reads : []),
    ...(item.kind === 'file' && actions.has('history') ? [needsServer('versions', $localize`Versiones`)] : []),
    ...(actions.has('share') || actions.has('admin') ? [needsServer('share', $localize`Compartir`)] : []),
    ...(item.kind !== 'file' && actions.has('admin') ? [needsServer('versioning', $localize`Política de versionado`)] : []),
    ...(actions.has('move') ? [needsServer('rename', $localize`Renombrar`), needsServer('move', $localize`Mover a…`)] : []),
    ...(actions.has('delete') ? [needsServer('trash', $localize`Enviar a la papelera`)] : []),
  ];
}
