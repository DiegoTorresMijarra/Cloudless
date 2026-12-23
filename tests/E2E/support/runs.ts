import { createHash, randomUUID } from 'node:crypto';
import { pwaUrl } from './config';
import type { setUp } from './jobs';

/** Agent of a Device simulated over HTTP (protocolo-backup.md 4): it only prepares Runs for the PWA to show. */
async function agent(token: string, path: string, body: unknown): Promise<Response> {
  const response = await fetch(`${pwaUrl}/api/backup/runs${path}`, {
    method: 'POST',
    headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json', 'devicecloud-protocol': '1' },
    body: JSON.stringify(body),
  });
  if (!response.ok) throw new Error(`POST /api/backup/runs${path} answered ${response.status}: ${await response.text()}`);
  return response;
}

/** A file of the manifest (by default over the source `Docs`), with the hash as the protocol wants it: `sha256:<hex>`. */
export function manifestFile(path: string, content = 'contenido', source = 'Docs') {
  return {
    source,
    path,
    size: Buffer.byteLength(content),
    mtime: '2026-11-01T10:00:00Z',
    sha256: `sha256:${createHash('sha256').update(content).digest('hex')}`,
  };
}

/** Opens a Run; reading the Jobs first records the last contact of the Device, as the agent does. */
async function openRun(token: string, jobId: string): Promise<string> {
  const jobs = await fetch(`${pwaUrl}/api/backup/device/jobs`, { headers: { authorization: `Bearer ${token}`, 'devicecloud-protocol': '1' } });
  if (!jobs.ok) throw new Error(`GET /api/backup/device/jobs answered ${jobs.status}: ${await jobs.text()}`);
  return ((await (await agent(token, '', { jobId, trigger: 'manual' })).json()) as { id: string }).id;
}

export interface ClientIssue {
  source: string;
  path: string;
  code: string;
}

/**
 * A whole Run with no uploads, over the source `Docs` unless another is given: `files` are declared with a content the
 * server already has (they are linked or unchanged) and `deletions` are the paths the Device says it no longer has
 * (issue 0171).
 */
export async function syncRun(
  token: string,
  jobId: string,
  files: string[],
  deletions: string[] = [],
  content = 'contenido',
  { source = 'Docs', clientIssues = [] as ClientIssue[] } = {},
): Promise<string> {
  const id = await openRun(token, jobId);
  const manifest = await agent(token, `/${id}/manifest`, {
    batchId: randomUUID(),
    entries: files.map((path) => manifestFile(path, content, source)),
    deletions: deletions.map((path) => ({ source, path })),
  });
  const { entries } = (await manifest.json()) as { entries: { result: string; code?: string }[] };
  const other = entries.find((e) => e.result !== 'link' && e.result !== 'unchanged');
  if (other) throw new Error(`The manifest asks to ${other.result} (${other.code ?? 'no code'}): the content must be on the server already`);
  const plan = { batchCount: 1, entryCount: files.length, deletionCount: deletions.length };
  // 202 means the server is still linking: the protocol says to repeat the same request after 1 to 5 s.
  while ((await agent(token, `/${id}/plan/close`, plan)).status === 202) await new Promise((resolve) => setTimeout(resolve, 1000));
  await completeRun(token, id, clientIssues);
  return id;
}

/**
 * Opens a Run and closes its plan: it stays `uploading` until something ends it, since nothing is uploaded.
 * `declaredBytes` is the size announced for each file, which is what the Run reserves (issue 0165).
 */
export async function uploadingRun(
  owner: Awaited<ReturnType<typeof setUp>>,
  jobId: string,
  paths: string[] = ['informe.txt'],
  declaredBytes?: number,
  source = 'Docs',
): Promise<string> {
  const token = owner.deviceToken;
  const id = await openRun(token, jobId);
  const entry = (path: string) => {
    const file = manifestFile(path, path, source);
    return declaredBytes === undefined ? file : { ...file, size: declaredBytes };
  };
  const manifest = await agent(token, `/${id}/manifest`, { batchId: randomUUID(), entries: paths.map(entry), deletions: [] });
  const { entries } = (await manifest.json()) as { entries: { result: string; code?: string }[] };
  const failed = entries.find((e) => e.result === 'error');
  if (failed) throw new Error(`The manifest rejects an entry (${failed.code ?? 'no code'})`);
  await agent(token, `/${id}/plan/close`, { batchCount: 1, entryCount: paths.length, deletionCount: 0 });
  return id;
}

export async function completeRun(token: string, runId: string, clientIssues: ClientIssue[] = []): Promise<void> {
  await agent(token, `/${runId}/complete`, { clientIssues });
}
