import { expect, type Page } from '@playwright/test';
import { pwaUrl } from './config';

/** Data helpers of the explorer (issues 0154 and 0155): state prepared through the API with a Bearer token. */
export async function api(bearer: string, method: string, path: string, body?: unknown): Promise<Response> {
  return fetch(`${pwaUrl}${path}`, {
    method,
    headers: { authorization: `Bearer ${bearer}`, ...(body === undefined ? {} : { 'content-type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
}

async function expectStatus(response: Response, ...expected: number[]): Promise<Response> {
  if (!expected.includes(response.status)) throw new Error(`${response.url} answered ${response.status}: ${await response.text()}`);
  return response;
}

export async function createFolder(bearer: string, parentId: string, name: string): Promise<string> {
  const response = await expectStatus(await api(bearer, 'POST', `/api/nodes/${parentId}/folders`, { name }), 201);
  return ((await response.json()) as { id: string }).id;
}

/** Ids of the children of a folder, by name. */
export async function childIds(bearer: string, parentId: string): Promise<Map<string, string>> {
  const response = await expectStatus(await api(bearer, 'GET', `/api/nodes/${parentId}/children?limit=200`), 200);
  const page = (await response.json()) as { items: { id: string; name: string }[] };
  return new Map(page.items.map((item) => [item.name, item.id]));
}

export async function childId(bearer: string, parentId: string, name: string): Promise<string> {
  const id = (await childIds(bearer, parentId)).get(name);
  if (!id) throw new Error(`no child ${name} in ${parentId}`);
  return id;
}

export async function setAce(bearer: string, nodeId: string, userId: string, ace: { allow?: string[]; deny?: string[] }): Promise<void> {
  await expectStatus(await api(bearer, 'PUT', `/api/nodes/${nodeId}/acl/entries/user/${userId}`, ace), 200, 201);
}

/** Sends a Node to the trash and purges it. */
export async function trashAndPurge(bearer: string, nodeId: string): Promise<void> {
  await expectStatus(await api(bearer, 'DELETE', `/api/nodes/${nodeId}`), 200);
  await expectStatus(await api(bearer, 'DELETE', `/api/trash/${nodeId}?confirm=true`), 200, 202, 204);
}

/** Waits until the server has generated the small thumbnail of a File (a background job). */
export async function waitForThumbnail(bearer: string, nodeId: string): Promise<void> {
  await expect
    .poll(async () => (await api(bearer, 'GET', `/api/nodes/${nodeId}/thumbnail?size=s`)).status, { timeout: 90_000 })
    .toBe(200);
}

/** A real JPEG of one color, drawn by the browser so the suite needs no binary fixtures. */
export async function jpeg(page: Page, color: string): Promise<Buffer> {
  const dataUrl = await page.evaluate((fill) => {
    const canvas = document.createElement('canvas');
    canvas.width = 320;
    canvas.height = 240;
    const context = canvas.getContext('2d')!;
    context.fillStyle = fill;
    context.fillRect(0, 0, 320, 240);
    return canvas.toDataURL('image/jpeg');
  }, color);
  return Buffer.from(dataUrl.split(',')[1], 'base64');
}
