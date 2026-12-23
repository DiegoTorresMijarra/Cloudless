import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export type NodeKind = 'folder' | 'file' | 'deviceroot';

export type NodeAction =
  | 'read'
  | 'write'
  | 'delete'
  | 'restore'
  | 'move'
  | 'history'
  | 'share'
  | 'admin'
  | 'backup.manage'
  | 'token.issue';

export interface NodeVersionSummary {
  readonly versionId: string;
  readonly size: number;
  readonly sourceMTime: string | null;
  readonly uploadedAt: string;
}

export interface NodeChild {
  readonly id: string;
  readonly kind: NodeKind;
  readonly name: string;
  readonly deviceId: string | null;
  readonly updatedAt: string;
  readonly current: NodeVersionSummary | null;
}

/** An ancestor (or the node itself) from the root; unreadable consecutive ancestors are one hidden segment. */
export type PathSegment = { readonly id: string; readonly name: string; readonly hidden?: never } | { readonly hidden: true };

export interface NodeDetail extends NodeChild {
  readonly spaceId: string;
  /** Null for a Space root and when the parent is not readable. */
  readonly parentId: string | null;
  readonly state: 'active' | 'trashed';
  readonly path: readonly PathSegment[];
}

export interface NodeChildPage {
  readonly items: readonly NodeChild[];
  readonly nextCursor: string | null;
}

export interface SearchResult {
  readonly id: string;
  readonly kind: NodeKind;
  readonly name: string;
  /** Absent when the parent is not readable. */
  readonly parentId?: string | null;
  /** From the searched folder to the parent of the result, trimmed like the breadcrumbs. */
  readonly path: readonly PathSegment[];
  readonly current?: { readonly size: number; readonly uploadedAt: string } | null;
}

/** A page may be empty and still have a `nextCursor`. */
export interface SearchPageResult {
  readonly items: readonly SearchResult[];
  readonly nextCursor: string | null;
}

/** Answer for one path: a `status`, or an `error` when the path itself is not valid. */
export interface PathLookup {
  readonly path: string;
  readonly status?: 'file' | 'folder' | 'blocked' | 'missing' | 'exists_hidden';
  readonly error?: string;
  readonly nodeId?: string;
  readonly size?: number;
  readonly sourceMTime?: string;
}

/** Nodes of the storage module (storage.md section 12). */
@Injectable({ providedIn: 'root' })
export class NodeApi {
  private readonly http = inject(HttpClient);

  get(nodeId: string): Observable<NodeDetail> {
    return this.http.get<NodeDetail>(url(nodeId));
  }

  createFolder(parentId: string, name: string): Observable<NodeDetail> {
    return this.http.post<NodeDetail>(`${url(parentId)}/folders`, { name });
  }

  /** What there is at each relative path under a folder; at most 1000, answered in the order asked. */
  pathLookup(nodeId: string, paths: readonly string[]): Observable<{ readonly results: readonly PathLookup[] }> {
    return this.http.post<{ results: PathLookup[] }>(`${url(nodeId)}/path-lookup`, { paths });
  }

  /** Renames (`name`) or moves (`parentId`); `confirm` accepts what a `confirmation_required` described. */
  update(nodeId: string, change: { name?: string; parentId?: string; confirm?: boolean }): Observable<void> {
    return this.http.patch<void>(url(nodeId), change);
  }

  /** To the trash of its Space, with its contents. */
  trash(nodeId: string): Observable<unknown> {
    return this.http.delete(url(nodeId));
  }

  children(nodeId: string, cursor: string | null, limit: number): Observable<NodeChildPage> {
    let params = new HttpParams().set('limit', limit);
    if (cursor !== null) params = params.set('cursor', cursor);
    return this.http.get<NodeChildPage>(`${url(nodeId)}/children`, { params });
  }

  /** What the caller may do on the node (authorization.md, `permissions/mine`). */
  myPermissions(nodeId: string): Observable<{ readonly actions: readonly NodeAction[] }> {
    return this.http.get<{ actions: NodeAction[] }>(`${url(nodeId)}/permissions/mine`);
  }

  search(nodeId: string, q: string, cursor: string | null, limit: number): Observable<SearchPageResult> {
    let params = new HttpParams().set('q', q).set('limit', limit);
    if (cursor !== null) params = params.set('cursor', cursor);
    return this.http.get<SearchPageResult>(`${url(nodeId)}/search`, { params });
  }

  /** Thumbnail; the image needs `Authorization`, so it cannot be an `<img src>` of the API. */
  thumbnail(nodeId: string, versionId: string, size: 's' | 'm' = 's'): Observable<Blob> {
    const params = new HttpParams().set('size', size).set('versionId', versionId);
    return this.http.get(`${url(nodeId)}/thumbnail`, { params, responseType: 'blob' });
  }
}

const url = (nodeId: string) => `/api/nodes/${encodeURIComponent(nodeId)}`;
