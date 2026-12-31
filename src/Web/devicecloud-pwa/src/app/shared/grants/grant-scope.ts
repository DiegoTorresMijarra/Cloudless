import { firstValueFrom } from 'rxjs';
import { ApiError, toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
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
  { label: $localize`Enviar a la papelera y borrar definitivamente`, actions: ['delete'] },
  { label: $localize`Restaurar`, actions: ['restore'] },
  { label: $localize`Gestionar copias de seguridad`, actions: ['backup.manage'] },
];

/** `gone`: it does not exist (or cannot be read); `denied`: no `token.issue` on it; `trashed`: in the trash. None is sent. */
export type FolderProblem = 'gone' | 'denied' | 'trashed';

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
      return node && !node.missing ? { id, path: node.path || node.name } : { id, path: null, problem: 'gone' };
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

/** The default of `Identity:ClientGrantMaxNodes`; the server may be set to another one, so it is not enforced here. */
const MAX_GRANT_FOLDERS = 50;

/** Where the server's rejection of a chosen scope is shown: a folder is marked, or a field gets the message. */
export interface ScopeRejection {
  readonly scope: GrantScope;
  readonly foldersError: string | null;
  readonly actionsError: string | null;
}

/** The errors of identity.md section 15.2 step 3 that are about the choice; null for any other one. */
export function scopeRejection(error: ApiError, scope: GrantScope): ScopeRejection | null {
  const rejection = { scope, foldersError: null, actionsError: null };
  // The server answers a grant over its limit with `invalid_scope` and no Node.
  const chosen = sendableFolderIds(scope).length;
  if (error.code === 'invalid_scope' && !error.nodeId && chosen > MAX_GRANT_FOLDERS)
    return {
      ...rejection,
      foldersError: $localize`Has elegido demasiadas carpetas (${chosen}:count:). Quita algunas: el máximo habitual es ${MAX_GRANT_FOLDERS}:max:.`,
    };
  switch (error.code) {
    case 'grant_scope_required':
      return { ...rejection, foldersError: describeError(error).text };
    case 'forbidden_scope_action':
      return {
        ...rejection,
        actionsError: $localize`Una aplicación no puede tener las acciones de compartir, administrar ni emitir Tokens`,
      };
    // `invalid_scope` names a Node only when it is in the trash.
    case 'invalid_scope':
    case 'node_action_denied':
    case 'node_not_found': {
      const problem: FolderProblem =
        error.code === 'node_not_found' ? 'gone' : error.code === 'invalid_scope' ? 'trashed' : 'denied';
      if (!scope.folders.some((folder) => folder.id === error.nodeId))
        return { ...rejection, foldersError: describeError(error).text };
      const folders = scope.folders.map((folder) => (folder.id === error.nodeId ? { ...folder, problem } : folder));
      return { ...rejection, scope: { ...scope, folders } };
    }
    default:
      return null;
  }
}
