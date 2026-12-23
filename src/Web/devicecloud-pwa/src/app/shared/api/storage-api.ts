import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** Business limits of the storage module (storage.md section 12.3). */
export interface StorageLimits {
  readonly searchMinChars: number;
  readonly zipMaxFiles: number;
  readonly zipMaxBytes: number;
}

@Injectable({ providedIn: 'root' })
export class StorageApi {
  private readonly http = inject(HttpClient);

  limits(): Observable<StorageLimits> {
    return this.http.get<StorageLimits>('/api/storage/limits');
  }
}
