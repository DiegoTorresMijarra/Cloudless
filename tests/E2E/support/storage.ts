import { accessTokenFor, userPassword } from './identity';
import { pwaUrl } from './config';

/**
 * Root Node of the personal Space of a user, through GET /api/spaces as that user. Tokens can only be issued over Nodes
 * that exist, are active and where the issuer has `token.issue` (issue 0088, authorization.md 7.8), so the specs use it
 * instead of an invented id.
 */
export async function personalRootNodeId(userName: string, password = userPassword): Promise<string> {
  const bearer = await accessTokenFor(userName, password);
  const response = await fetch(`${pwaUrl}/api/spaces`, { headers: { authorization: `Bearer ${bearer}` } });
  if (!response.ok) throw new Error(`GET /api/spaces answered ${response.status}: ${await response.text()}`);
  const spaces = (await response.json()) as { kind: string; rootNodeId: string }[];
  const personal = spaces.find((s) => s.kind === 'personal');
  if (!personal) throw new Error(`${userName} has no personal Space`);
  return personal.rootNodeId;
}
