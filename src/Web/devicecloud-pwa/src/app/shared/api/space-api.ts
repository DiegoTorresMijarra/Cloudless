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

export interface SpaceVersioning {
  readonly enabled: boolean;
  readonly maxVersions: number | null;
  readonly maxAgeDays: number | null;
}

/** A Space as the administration shows it (`SpaceResponse`). */
export interface SpaceDetail extends Space {
  readonly state: 'active' | 'deleting';
  readonly ownerUserId: string;
  readonly ownerInactiveSince: string | null;
  readonly trashDays: number;
  readonly versioning: SpaceVersioning;
  readonly createdAt: string;
}

export interface CreateSpaceRequest {
  readonly name: string;
  readonly ownerUserId: string;
  /** Bytes; null: no limit. Versioning and trash are left to the defaults of the installation. */
  readonly quotaBytes: number | null;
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

const spaceUrl = (id: string): string => `/api/spaces/${encodeURIComponent(id)}`;

@Injectable({ providedIn: 'root' })
export class SpaceApi {
  private readonly http = inject(HttpClient);

  /** The Spaces whose root the caller can read. */
  list(): Observable<readonly Space[]> {
    return this.http.get<readonly Space[]>('/api/spaces');
  }

  /** The Spaces the caller can read that are not being deleted, for the administration. */
  listManaged(ownerUserId: string | null): Observable<readonly SpaceDetail[]> {
    const params = ownerUserId === null ? new HttpParams() : new HttpParams().set('ownerUserId', ownerUserId);
    return this.http.get<readonly SpaceDetail[]>('/api/spaces', { params });
  }

  get(id: string): Observable<SpaceDetail> {
    return this.http.get<SpaceDetail>(spaceUrl(id));
  }

  create(request: CreateSpaceRequest): Observable<SpaceDetail> {
    return this.http.post<SpaceDetail>('/api/spaces', request);
  }

  rename(id: string, name: string): Observable<void> {
    return this.http.patch<void>(spaceUrl(id), { name });
  }

  setQuota(id: string, quotaBytes: number | null): Observable<void> {
    return this.http.put<void>(`${spaceUrl(id)}/quota`, { quotaBytes });
  }

  setTrashDays(id: string, trashDays: number): Observable<void> {
    return this.http.patch<void>(spaceUrl(id), { trashDays });
  }

  /** `409 confirmation_required` with `affectedVersions` when less history is kept and `confirm` is false. */
  setVersioning(id: string, versioning: SpaceVersioning, confirm: boolean): Observable<void> {
    return this.http.put<void>(`${spaceUrl(id)}/versioning`, { ...versioning, confirm });
  }

  changeOwner(id: string, ownerUserId: string): Observable<void> {
    return this.http.put<void>(`${spaceUrl(id)}/owner`, { ownerUserId });
  }

  /** `202`: the Space is marked as being deleted and purged in the background. */
  remove(id: string, confirmName: string): Observable<void> {
    return this.http.delete<void>(spaceUrl(id), { body: { confirmName } });
  }

  reassignFrom(userId: string, toUserId: string): Observable<{ readonly reassignedSpaceIds: readonly string[] }> {
    return this.http.post<{ readonly reassignedSpaceIds: readonly string[] }>(`/api/admin/users/${encodeURIComponent(userId)}/spaces/reassign`, { toUserId });
  }

  sharedWithMe(cursor: string | null): Observable<SharedPage> {
    const params = cursor === null ? new HttpParams() : new HttpParams().set('cursor', cursor);
    return this.http.get<SharedPage>('/api/me/shared', { params });
  }
}
