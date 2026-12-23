/* Data for the explorer specs. Not imported by application code. */
import { NodeChild, NodeDetail, PathSegment } from '../../shared/api/node-api';

export const file = (id: string, name = `${id}.jpg`): NodeChild => ({
  id,
  name,
  kind: 'file',
  deviceId: null,
  updatedAt: '2026-03-05T09:07:00Z',
  current: { versionId: `v-${id}`, size: 1536, sourceMTime: null, uploadedAt: '2026-03-05T09:07:00Z' },
});

export const folder = (id: string, name = id): NodeChild => ({
  id,
  name,
  kind: 'folder',
  deviceId: null,
  updatedAt: '2026-03-05T09:07:00Z',
  current: null,
});

export const detail = (id: string, path: readonly PathSegment[], over: Partial<NodeDetail> = {}): NodeDetail => ({
  ...folder(id, (path.at(-1) as { name: string }).name),
  spaceId: 's1',
  parentId: path.length > 1 ? ((path.at(-2) as { id?: string }).id ?? null) : null,
  state: 'active',
  path,
  ...over,
});
