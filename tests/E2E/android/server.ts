import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { pwaUrl } from '../support/config';
import { accessTokenFor, createActiveUser, installationCodeFromLogs, serverContainer, setupRequired, superadmin, userPassword } from '../support/identity';
import { api } from '../support/nodes';
import { answersIn, requestsIn } from './server-log';

/** What the server keeps: every scenario is checked here, not on the screen of the app. */

async function json<T>(bearer: string, path: string): Promise<T> {
  const response = await api(bearer, 'GET', path);
  if (!response.ok) throw new Error(`GET ${path.split('?')[0]} answered ${response.status}`);
  return (await response.json()) as T;
}

/** A new active user for a group; the first one creates the superadmin of a fresh stack. */
export async function newUser(): Promise<{ userName: string; password: string; bearer: () => Promise<string> }> {
  if (await setupRequired()) {
    const response = await fetch(`${pwaUrl}/api/setup`, {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ installationCode: installationCodeFromLogs(), ...superadmin }),
    });
    if (response.status !== 201) throw new Error(`POST /api/setup answered ${response.status}`);
  }
  const user = await createActiveUser('user', 'e2e-android');
  return { userName: user.userName, password: userPassword, bearer: () => accessTokenFor(user.userName, userPassword) };
}

export interface Space {
  id: string;
  name: string;
  kind: string;
  rootNodeId: string;
}

export async function personalSpace(bearer: string): Promise<Space> {
  const space = (await json<Space[]>(bearer, '/api/spaces')).find((s) => s.kind === 'personal');
  if (!space) throw new Error('the user has no personal Space');
  return space;
}

interface Child {
  id: string;
  kind: string;
  name: string;
  deviceId: string | null;
}

async function children(bearer: string, nodeId: string): Promise<Child[]> {
  const items: Child[] = [];
  let cursor: string | null = null;
  do {
    const query: string = cursor ? `&cursor=${encodeURIComponent(cursor)}` : '';
    const page: { items: Child[]; nextCursor: string | null } = await json(bearer, `/api/nodes/${nodeId}/children?limit=200${query}`);
    items.push(...page.items);
    cursor = page.nextCursor ?? null;
  } while (cursor);
  return items;
}

export interface ServerFile {
  id: string;
  name: string;
  sha256: string;
  versions: number;
}

/** Every file under a folder, with the hash of its content and how many Versions it has. */
export async function files(bearer: string, nodeId: string): Promise<ServerFile[]> {
  const found: ServerFile[] = [];
  for (const child of await children(bearer, nodeId)) {
    if (child.kind !== 'file') {
      found.push(...(await files(bearer, child.id)));
      continue;
    }
    const content = await api(bearer, 'GET', `/api/nodes/${child.id}/content`);
    if (!content.ok) throw new Error(`the content of ${child.name} answered ${content.status}`);
    const sha256 = createHash('sha256').update(Buffer.from(await content.arrayBuffer())).digest('hex');
    const body = await json<unknown[] | { items: unknown[] }>(bearer, `/api/nodes/${child.id}/versions`);
    found.push({ id: child.id, name: child.name, sha256, versions: (Array.isArray(body) ? body : body.items).length });
  }
  return found.sort((a, b) => a.name.localeCompare(b.name));
}

/** The DeviceRoot of a Device in the personal Space, and the folder of each source inside it. */
export async function deviceRoot(bearer: string, deviceId: string): Promise<{ id: string; sources: Map<string, string> }> {
  const pending = [(await personalSpace(bearer)).rootNodeId];
  for (let at = pending.shift(); at; at = pending.shift()) {
    for (const child of await children(bearer, at)) {
      if (child.kind === 'file') continue;
      if (child.deviceId === deviceId) {
        return { id: child.id, sources: new Map((await children(bearer, child.id)).map((c) => [c.name, c.id])) };
      }
      pending.push(child.id);
    }
  }
  throw new Error(`no DeviceRoot of the Device ${deviceId}`);
}

export async function devices(bearer: string): Promise<{ id: string; name: string; status: string }[]> {
  return json(bearer, '/api/devices?includeRevoked=true');
}

export async function trashedNames(bearer: string): Promise<string[]> {
  const space = await personalSpace(bearer);
  const page = await json<{ items: { name: string }[] }>(bearer, `/api/spaces/${space.id}/trash?limit=200`);
  return page.items.map((item) => item.name).sort();
}

export async function jobs(bearer: string, deviceId: string): Promise<{ id: string; name: string }[]> {
  const body = await json<{ id: string; name: string }[] | { items: { id: string; name: string }[] }>(bearer, `/api/backup/jobs?deviceId=${deviceId}`);
  return Array.isArray(body) ? body : body.items;
}

export interface Run {
  id: string;
  state: string;
  startedAt: string;
  finishedAt: string | null;
  endReason: string | null;
  stats: { uploaded: number; linked: number; deleted: number; deletionPending: number; notUploaded: number };
}

export async function runs(bearer: string, jobId: string): Promise<Run[]> {
  return (await json<{ items: Run[] }>(bearer, `/api/backup/jobs/${jobId}/runs?limit=200`)).items;
}

export async function runIssues(bearer: string, runId: string): Promise<{ source: string; path: string; code: string }[]> {
  return (await json<{ items: { source: string; path: string; code: string }[] }>(bearer, `/api/backup/runs/${runId}/issues`)).items;
}

/** The folders directly under a folder, by name. */
export async function folders(bearer: string, nodeId: string): Promise<Map<string, string>> {
  return new Map((await children(bearer, nodeId)).filter((child) => child.kind !== 'file').map((child) => [child.name, child.id]));
}

export async function forceRelink(bearer: string, deviceId: string): Promise<void> {
  const response = await api(bearer, 'POST', `/api/devices/${deviceId}/force-relink`);
  if (response.status !== 204) throw new Error(`POST force-relink answered ${response.status}`);
}

const serverLog = () =>
  execFileSync('docker', ['logs', serverContainer], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], maxBuffer: 256 * 1024 * 1024 });

/** What the server was asked to do over TLS, from its request log. */
export const requestLog = (): string[] => requestsIn(serverLog());

/** What it answered to each, as `METHOD path status`. */
export const responseLog = (): string[] => answersIn(serverLog());
