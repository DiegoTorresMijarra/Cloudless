import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { NodeApi } from '../api/node-api';
import { TOKEN_ACTIONS, TokenAction } from '../api/token-api';

export interface GrantActionGroup {
  readonly label: string;
  readonly actions: readonly TokenAction[];
}

/** Plain language labels of pwa.md §16.3. `share`, `admin` and `token.issue` are never offered. */
export const GRANT_ACTION_GROUPS: readonly GrantActionGroup[] = [
  { label: $localize`Ver y descargar`, actions: ['read'] },
  { label: $localize`Ver Versiones anteriores`, actions: ['history'] },
  { label: $localize`Crear y modificar`, actions: ['write'] },
  { label: $localize`Mover y renombrar`, actions: ['move'] },
  { label: $localize`Enviar a la papelera`, actions: ['delete'] },
  { label: $localize`Restaurar`, actions: ['restore'] },
  { label: $localize`Gestionar copias de seguridad`, actions: ['backup.manage'] },
];

/** `gone`: it does not exist (or cannot be read); `denied`: no `token.issue` on it. Neither is sent. */
export type FolderProblem = 'gone' | 'denied';

export interface GrantFolder {
  readonly id: string;
  /** Path or name chosen by users: untrusted text. Null when the server no longer tells it. */
  readonly path: string | null;
  readonly problem?: FolderProblem;
}

export interface GrantScope {
  readonly folders: readonly GrantFolder[];
  readonly actions: readonly TokenAction[];
  readonly requireApproval: boolean;
}

export const EMPTY_SCOPE: GrantScope = { folders: [], actions: [], requireApproval: false };

/** A Node of a grant: the one that no longer exists (or is not visible) comes without name nor path. */
export type GrantNode =
  | { readonly id: string; readonly name: string; readonly path: string; readonly missing?: false }
  | { readonly id: string; readonly missing: true };

/** The grant in force as the server tells it. */
export interface GrantData {
  readonly scopeNodeIds: readonly string[];
  readonly scopeActions: readonly string[];
  readonly requireOutOfBandApproval: boolean;
  readonly nodes: readonly GrantNode[];
}

export function scopeOfGrant(grant: GrantData): GrantScope {
  const nodes = new Map(grant.nodes.map((node) => [node.id, node]));
  return {
    folders: grant.scopeNodeIds.map((id) => {
      const node = nodes.get(id);
      return node ? { id, path: (node as { path: string }).path || (node as { name: string }).name } : { id, path: null, problem: 'gone' };
    }),
    actions: TOKEN_ACTIONS.filter((action) => grant.scopeActions.includes(action)),
    requireApproval: grant.requireOutOfBandApproval,
  };
}

export const sendableFolderIds = (scope: GrantScope): string[] =>
  scope.folders.filter((folder) => !folder.problem).map((folder) => folder.id);

/** Marks the folders that can no longer be granted by the caller. An unexpected failure leaves it to the server. */
export function checkGrantable(nodes: NodeApi, folders: readonly GrantFolder[]): Promise<GrantFolder[]> {
  return Promise.all(
    folders.map(async (folder): Promise<GrantFolder> => {
      if (folder.problem) return folder;
      try {
        const { actions } = await firstValueFrom(nodes.myPermissions(folder.id));
        return actions.includes('token.issue') ? folder : { ...folder, problem: 'denied' };
      } catch (error) {
        return toApiError(error).status === 404 ? { ...folder, problem: 'gone' } : folder;
      }
    }),
  );
}
