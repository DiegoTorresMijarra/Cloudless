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

/** A file of the manifest; `valid: false` gives a path the server rejects with `invalid_path`. */
export function manifestFile(path: string, content = 'contenido') {
  return {
    source: 'Docs',
    path,
    size: Buffer.byteLength(content),
    mtime: '2026-11-01T10:00:00Z',
    sha256: createHash('sha256').update(content).digest('hex'),
  };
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
): Promise<string> {
  const token = owner.deviceToken;
  // As the agent does before a Run: reading its Jobs records the last contact of the Device.
  const jobs = await fetch(`${pwaUrl}/api/backup/device/jobs`, { headers: { authorization: `Bearer ${token}`, 'devicecloud-protocol': '1' } });
  if (!jobs.ok) throw new Error(`GET /api/backup/device/jobs answered ${jobs.status}: ${await jobs.text()}`);
  const { id } = (await (await agent(token, '', { jobId, trigger: 'manual' })).json()) as { id: string };
  await agent(token, `/${id}/manifest`, { batchId: randomUUID(), entries: paths.map((path) => {
      const file = manifestFile(path, path);
      // Only an accepted entry reserves quota, and the protocol takes the hash as `sha256:<hex>`.
      return declaredBytes === undefined ? file : { ...file, size: declaredBytes, sha256: `sha256:${file.sha256}` };
    }),
    deletions: [],
  });
  await agent(token, `/${id}/plan/close`, { batchCount: 1, entryCount: paths.length, deletionCount: 0 });
  return id;
}

export async function completeRun(token: string, runId: string, clientIssues: { source: string; path: string; code: string }[] = []): Promise<void> {
  await agent(token, `/${runId}/complete`, { clientIssues });
}
