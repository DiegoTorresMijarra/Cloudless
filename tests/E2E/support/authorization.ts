import { randomBytes } from 'node:crypto';
import { pwaUrl } from './config';

/**
 * Data helpers for the authorization screens (issue 0095). They prepare state through the API with a Bearer token
 * (`accessTokenFor`), never to drive the browser.
 */
async function call<T>(bearer: string, method: string, path: string, body: unknown, expected: number[]): Promise<T> {
  const response = await fetch(`${pwaUrl}${path}`, {
    method,
    headers: { authorization: `Bearer ${bearer}`, ...(body === undefined ? {} : { 'content-type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (!expected.includes(response.status)) throw new Error(`${method} ${path} answered ${response.status}: ${await response.text()}`);
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

/** Unique name for a group or a Espacio so the specs do not collide on a shared stack. */
export const uniqueName = (prefix: string): string => `${prefix} ${randomBytes(3).toString('hex')}`;

export interface CreatedSpace {
  id: string;
  name: string;
  rootNodeId: string;
}

export function createSpace(bearer: string, name: string, ownerUserId: string): Promise<CreatedSpace> {
  return call(bearer, 'POST', '/api/spaces', { name, ownerUserId }, [201]);
}

export function createGroup(bearer: string, name: string): Promise<{ id: string; name: string }> {
  return call(bearer, 'POST', '/api/admin/groups', { name }, [201]);
}

export function addGroupMember(bearer: string, groupId: string, userId: string): Promise<void> {
  return call(bearer, 'PUT', `/api/admin/groups/${groupId}/members/${userId}`, undefined, [204]);
}

export function assignUserToAdmin(bearer: string, adminId: string, userId: string): Promise<void> {
  return call(bearer, 'PUT', `/api/admin/admins/${adminId}/assignments/users/${userId}`, undefined, [204]);
}

export function assignSpaceToAdmin(bearer: string, adminId: string, spaceId: string): Promise<void> {
  return call(bearer, 'PUT', `/api/admin/admins/${adminId}/assignments/spaces/${spaceId}`, undefined, [204]);
}

/** Grants `read` on a Nodo to a group, so the group has one ACE (the delete confirmation shows the count). A first grant answers 201 (200 is an update). */
export function grantGroupRead(bearer: string, nodeId: string, groupId: string): Promise<void> {
  return call(bearer, 'PUT', `/api/nodes/${nodeId}/acl/entries/group/${groupId}`, { allow: ['read'] }, [201]);
}

/** Status of a GET, to assert what the API answers to a principal that must not use it. */
export async function statusOf(bearer: string, path: string): Promise<number> {
  const response = await fetch(`${pwaUrl}${path}`, { headers: { authorization: `Bearer ${bearer}` } });
  return response.status;
}
