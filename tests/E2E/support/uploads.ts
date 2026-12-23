import { randomBytes } from 'node:crypto';
import { pwaUrl } from './config';

/**
 * Test client of the interactive uploads (ingest.md 12): registers a batch with POST /api/uploads/interactive and sends
 * each file by tus, as the PWA does. It only prepares data; it never drives the browser.
 */
export interface TestFile {
  /** Path relative to the destination folder, with `/`. Missing folders are created by the server. */
  path: string;
  content: Buffer;
}

export interface UploadedFile {
  path: string;
  uploadId: string;
}

/** `InteractiveBatchMaxItems` of the server. */
const batchSize = 500;

/** Below the request body limit of the server (30 000 000 bytes). */
const patchSize = 8 * 1024 * 1024;

export async function uploadFiles(bearer: string, parentNodeId: string, files: TestFile[], concurrency = 8): Promise<UploadedFile[]> {
  const uploaded: UploadedFile[] = [];
  for (let start = 0; start < files.length; start += batchSize) {
    const batch = files.slice(start, start + batchSize);
    const registered = await register(bearer, parentNodeId, batch);
    let next = 0;
    const worker = async (): Promise<void> => {
      for (let index = next++; index < batch.length; index = next++) {
        await transfer(bearer, registered[index], batch[index]);
        uploaded.push({ path: batch[index].path, uploadId: registered[index] });
      }
    };
    await Promise.all(Array.from({ length: Math.min(concurrency, batch.length) }, worker));
  }
  return uploaded;
}

async function register(bearer: string, parentNodeId: string, files: TestFile[]): Promise<string[]> {
  const mtime = new Date().toISOString();
  const response = await send(`${pwaUrl}/api/uploads/interactive`, {
    method: 'POST',
    headers: { authorization: `Bearer ${bearer}`, 'content-type': 'application/json' },
    body: JSON.stringify({
      parentNodeId,
      items: files.map((file, index) => ({
        clientKey: `${index}-${randomBytes(4).toString('hex')}`,
        relativePath: file.path,
        size: file.content.length,
        mtime,
        namePolicy: 'AddVersion',
      })),
    }),
  });
  if (response.status !== 201) throw new Error(`POST /api/uploads/interactive answered ${response.status}: ${await response.text()}`);
  const body = (await response.json()) as { items: { uploadId?: string; error?: { code: string } }[] };
  return body.items.map((item, index) => {
    if (!item.uploadId) throw new Error(`${files[index].path} was refused: ${item.error?.code}`);
    return item.uploadId;
  });
}

async function transfer(bearer: string, uploadId: string, file: TestFile): Promise<void> {
  const headers = { authorization: `Bearer ${bearer}`, 'tus-resumable': '1.0.0' };
  const created = await send(`${pwaUrl}/uploads`, {
    method: 'POST',
    headers: {
      ...headers,
      'upload-length': String(file.content.length),
      'upload-metadata': `uploadId ${Buffer.from(uploadId).toString('base64')}`,
    },
  });
  const location = created.headers.get('location');
  if (created.status !== 201 || !location) throw new Error(`POST /uploads of ${file.path} answered ${created.status}: ${await created.text()}`);
  const url = new URL(location, pwaUrl).href;
  let offset = 0;
  do {
    const patched = await send(url, {
      method: 'PATCH',
      headers: { ...headers, 'upload-offset': String(offset), 'content-type': 'application/offset+octet-stream' },
      body: new Uint8Array(file.content.subarray(offset, offset + patchSize)),
    });
    if (patched.status !== 204) throw new Error(`PATCH of ${file.path} answered ${patched.status}: ${await patched.text()}`);
    offset += patchSize;
  } while (offset < file.content.length);
}

/** The server answers 429 or 503 with Retry-After when it is busy (ingest.md 12.4): wait what it says and repeat. */
async function send(url: string, init: RequestInit): Promise<Response> {
  for (let attempt = 0; ; attempt++) {
    const response = await fetch(url, init);
    if ((response.status !== 429 && response.status !== 503) || attempt === 20) return response;
    const seconds = Number(response.headers.get('retry-after') ?? 1);
    await new Promise((resolve) => setTimeout(resolve, seconds * 1000));
  }
}
