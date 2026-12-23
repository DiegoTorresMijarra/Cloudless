import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { SpaceVersioning } from './space-api';

/** Business limits of the storage module (storage.md section 12.3). */
export interface StorageLimits {
  readonly searchMinChars: number;
  readonly zipMaxFiles: number;
  readonly zipMaxBytes: number;
}

/** `GET /api/nodes/{id}/versioning`. `inheritedFromNodeId` is the folder itself when the policy is its own. */
export interface FolderVersioning {
  readonly override: SpaceVersioning | null;
  readonly effective: SpaceVersioning;
  readonly inheritedFromNodeId: string | null;
}

const versioningUrl = (nodeId: string): string => `/api/nodes/${encodeURIComponent(nodeId)}/versioning`;

@Injectable({ providedIn: 'root' })
export class StorageApi {
  private readonly http = inject(HttpClient);

  limits(): Observable<StorageLimits> {
    return this.http.get<StorageLimits>('/api/storage/limits');
  }

  folderVersioning(nodeId: string): Observable<FolderVersioning> {
    return this.http.get<FolderVersioning>(versioningUrl(nodeId));
  }

  /** `409 confirmation_required` with `affectedVersions` when less history is kept and `confirm` is false. */
  setFolderVersioning(nodeId: string, policy: SpaceVersioning, confirm: boolean): Observable<void> {
    return this.http.put<void>(versioningUrl(nodeId), { ...policy, confirm });
  }

  removeFolderVersioning(nodeId: string, confirm: boolean): Observable<void> {
    return this.http.delete<void>(versioningUrl(nodeId), { body: { confirm } });
  }
}
