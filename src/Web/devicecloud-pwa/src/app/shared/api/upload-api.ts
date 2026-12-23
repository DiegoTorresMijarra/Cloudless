import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export interface UploadLimits {
  readonly maxFileBytes: number;
  readonly maxPatchBytes: number;
  readonly maxConcurrentPatches: number;
  readonly maxBatchItems: number;
}

export interface UploadItemRequest {
  readonly clientKey: string;
  readonly relativePath: string;
  readonly size: number;
  readonly mtime: string;
  readonly namePolicy: 'FailIfExists' | 'AddVersion' | 'CreateWithSuffix';
}

export interface RegisteredBatch {
  readonly batchId: string;
  readonly items: readonly { readonly clientKey: string; readonly uploadId?: string; readonly error?: { readonly code: string } }[];
}

export interface UploadStatus {
  readonly uploadId: string;
  readonly state: string;
  readonly result?: string;
  readonly nodeId?: string;
  readonly finalName?: string;
  readonly error?: { readonly code: string; readonly retryable: boolean };
}

export interface FinalizeResponse {
  readonly result?: string;
  readonly state?: string;
}

/** REST side of the interactive uploads (ingest.md section 7). The bytes go through tus. */
@Injectable({ providedIn: 'root' })
export class UploadApi {
  private readonly http = inject(HttpClient);

  limits(): Observable<UploadLimits> {
    return this.http.get<UploadLimits>('/api/uploads/limits');
  }

  register(parentNodeId: string, items: readonly UploadItemRequest[]): Observable<RegisteredBatch> {
    return this.http.post<RegisteredBatch>('/api/uploads/interactive', { parentNodeId, items });
  }

  cancel(uploadId: string): Observable<void> {
    return this.http.post<void>(`/api/uploads/${encodeURIComponent(uploadId)}/cancel`, null);
  }

  cancelBatch(batchId: string): Observable<void> {
    return this.http.delete<void>(`/api/uploads/interactive/${encodeURIComponent(batchId)}`);
  }

  status(uploadId: string): Observable<UploadStatus> {
    return this.http.get<UploadStatus>(`/api/uploads/${encodeURIComponent(uploadId)}`);
  }

  finalize(uploadId: string): Observable<FinalizeResponse> {
    return this.http.post<FinalizeResponse>(`/api/uploads/${encodeURIComponent(uploadId)}/finalize`, null);
  }
}
