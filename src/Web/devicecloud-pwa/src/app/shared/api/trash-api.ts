import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { Author } from './content-api';
import { NodeKind } from './node-api';

/** A trash root (storage.md section 6.7). `originalPath` comes trimmed: hidden folders are `…`. */
export interface TrashEntry {
  readonly nodeId: string;
  readonly name: string;
  readonly kind: NodeKind;
  readonly originalPath: string;
  readonly trashedAt: string;
  readonly trashedBy: Author | null;
  readonly expiresAt: string;
  readonly sizeBytes: number;
}

/** A page may be empty and still have a cursor: the listing is filtered by `read`. */
export interface TrashPage {
  readonly items: readonly TrashEntry[];
  readonly nextCursor: string | null;
}

const rootUrl = (nodeId: string): string => `/api/trash/${encodeURIComponent(nodeId)}`;
const spaceUrl = (spaceId: string): string => `/api/spaces/${encodeURIComponent(spaceId)}/trash`;

@Injectable({ providedIn: 'root' })
export class TrashApi {
  private readonly http = inject(HttpClient);

  list(spaceId: string, cursor: string | null = null): Observable<TrashPage> {
    const params = cursor === null ? undefined : new HttpParams().set('cursor', cursor);
    return this.http.get<TrashPage>(spaceUrl(spaceId), { params });
  }

  restore(nodeId: string, newName?: string): Observable<void> {
    return this.http.post<void>(`${rootUrl(nodeId)}/restore`, newName === undefined ? {} : { newName });
  }

  /** Irreversible: the caller has asked before. */
  purge(nodeId: string): Observable<void> {
    return this.http.delete<void>(rootUrl(nodeId), { body: { confirm: true } });
  }

  empty(spaceId: string): Observable<{ purgedRoots: number }> {
    return this.http.post<{ purgedRoots: number }>(`${spaceUrl(spaceId)}/empty`, { confirm: true });
  }
}
