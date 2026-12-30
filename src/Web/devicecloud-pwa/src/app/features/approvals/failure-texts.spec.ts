import { failureText } from './approval-labels';

const UNSURE = 'No se sabe si llegó a hacerse algo; compruébalo antes de pedirlo otra vez';

/** What the use cases behind the approvable operations answer: it cannot be read from the operations themselves. */
const USE_CASE_CODES = [
  // identity.issue_token
  'invalid_request', 'invalid_token_name', 'invalid_token_kind', 'invalid_scope', 'forbidden_scope_action', 'expiration_required',
  'expiration_too_long', 'scope_exceeds_requester', 'expiration_exceeds_requester', 'node_not_found', 'node_action_denied',
  // identity.manage_user
  'username_taken', 'invalid_username', 'invalid_display_name', 'role_not_assignable', 'user_not_manageable', 'user_not_found',
  'user_not_pending', 'user_not_active', 'user_not_deactivated', 'last_superadmin', 'cannot_deactivate_self',
  'user_management_not_allowed', 'insufficient_role', 'concurrent_update',
  // ACL
  'not_a_folder', 'principal_not_found', 'principal_not_active', 'ace_affects_self', 'share_exceeds_own_permissions', 'ace_not_found',
  'acl_too_large', 'invalid_principal_type', 'invalid_action', 'empty_ace', 'conflicting_flags', 'inheritance_not_applicable',
  'session_kind_not_allowed',
  // Storage
  'node_in_trash', 'not_in_trash', 'not_a_trash_root', 'parent_in_trash', 'root_node_immutable', 'invalid_move', 'parent_not_folder',
  'max_depth_exceeded', 'device_root_nesting', 'device_root_cross_space_move', 'cross_space_move_not_allowed',
  'move_requires_superadmin', 'move_too_large', 'name_conflict', 'invalid_name', 'space_deleting', 'purge_in_progress',
  'version_not_found', 'cannot_delete_current_version', 'version_already_current', 'not_a_file', 'blob_unavailable',
  'device_root_read_only_for_ai', 'quota_exceeded', 'content_too_large', 'device_root_conflict',
  // Backup
  'job_not_found', 'job_disabled', 'job_name_taken', 'job_limit_reached', 'revision_required', 'revision_mismatch', 'run_not_found',
  'run_not_active', 'run_not_manageable', 'invalid_schedule', 'invalid_filter', 'invalid_path', 'too_many_sources',
  'source_name_taken', 'device_not_active', 'device_not_found', 'device_root_in_trash', 'invalid_client_path',
  'confirmation_required', 'job_not_authorized', 'job_target_unavailable',
];

/** The catalogs and the operations of the server, read from its sources: a new code without a text fails here. */
async function serverCodes(): Promise<{ catalog: Set<string>; referenced: string[] }> {
  const name = 'node:fs';
  const fs = await import(/* @vite-ignore */ name);
  const modules = '../../Server/Modules';
  const constants = new Map<string, string>();
  const operations: string[] = [];
  for (const path of fs.readdirSync(modules, { recursive: true }) as string[]) {
    if (!path.endsWith('.cs') || /[\\/](bin|obj)[\\/]/.test(path)) continue;
    const source = fs.readFileSync(`${modules}/${path}`, 'utf8') as string;
    for (const [, type, body] of source.matchAll(/static class (\w*ErrorCodes|AclErrors|ApprovalTexts)\b([\s\S]*?)\n\}/g))
      for (const [, key, value] of body.matchAll(/const string (\w+) = "(\w+)"/g)) constants.set(`${type}.${key}`, value);
    if (/:\s*(IApprovalOperation|StorageApprovalOperation\()/.test(source)) operations.push(source);
  }
  const referenced = operations.flatMap((source) =>
    [...source.matchAll(/\b(?:\w*ErrorCodes|AclErrors|ApprovalTexts)\.\w+/g)].flatMap(([reference]) => constants.get(reference) ?? []),
  );
  return { catalog: new Set(constants.values()), referenced: [...new Set(referenced)] };
}

const own = (code: string) => {
  const text = failureText(code);
  return !text.includes('Algo ha fallado') && !text.includes('El servidor está ocupado');
};

describe('failure texts of an approved operation (issue 0292)', () => {
  it('has a text for every code of the server catalogs that an operation can give', async () => {
    const { catalog, referenced } = await serverCodes();
    expect(referenced.length).toBeGreaterThanOrEqual(10);
    expect(USE_CASE_CODES.filter((code) => !catalog.has(code))).toEqual([]);
    expect([...new Set([...referenced, ...USE_CASE_CODES])].filter((code) => !own(code))).toEqual([]);
  });

  it.each(['timeout', 'execution_failed'])('does not promise that nothing was done after %s', (code) => {
    expect(failureText(code)).toBe(UNSURE);
  });
});
