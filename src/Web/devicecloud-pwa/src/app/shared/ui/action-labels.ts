import { NodeAction } from '../api/node-api';

/** The actions of the catalog in words (`authorization.md` 2.3). */
export const ACTION_LABELS: Readonly<Record<NodeAction, string>> = {
  read: $localize`Leer`,
  write: $localize`Escribir`,
  delete: $localize`Borrar`,
  restore: $localize`Restaurar`,
  move: $localize`Mover`,
  history: $localize`Ver el historial`,
  share: $localize`Compartir`,
  admin: $localize`Administrar`,
  'backup.manage': $localize`Gestionar copias`,
  'token.issue': $localize`Emitir tokens`,
};
