import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { NodeAction, NodeKind } from './node-api';

export interface Space {
  readonly id: string;
  readonly name: string;
  readonly kind: 'personal' | 'shared';
  readonly ownerUserId: string | null;
  readonly rootNodeId: string;
  readonly usage: {
    readonly usedBytes: number;
    readonly quotaBytes: number | null;
    readonly percent: number | null;
    readonly reservedBytes: number;
  };
}

export interface SharedItem {
  readonly nodeId: string;
  readonly spaceId: string;
  readonly name: string;
  readonly kind: NodeKind;
  /** Who the access comes from: an entry for the user or for one of their Groups. */
  readonly via: { readonly type: 'user' | 'group'; readonly id: string; readonly name: string };
  readonly actions: readonly NodeAction[];
}

export interface SharedPage {
  readonly items: readonly SharedItem[];
  readonly nextCursor: string | null;
}

@Injectable({ providedIn: 'root' })
export class SpaceApi {
  private readonly http = inject(HttpClient);

  /** The Spaces whose root the caller can read. */
  list(): Observable<readonly Space[]> {
    return this.http.get<readonly Space[]>('/api/spaces');
  }

  sharedWithMe(cursor: string | null): Observable<SharedPage> {
    const params = cursor === null ? new HttpParams() : new HttpParams().set('cursor', cursor);
    return this.http.get<SharedPage>('/api/me/shared', { params });
  }
}
