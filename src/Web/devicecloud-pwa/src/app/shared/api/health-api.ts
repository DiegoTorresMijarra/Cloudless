import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** Last pass of a maintenance job; `status` is `Running`, `Succeeded` or `Failed`. */
export interface MaintenanceLastRun {
  readonly startedAt: string;
  readonly finishedAt?: string | null;
  readonly status: string;
}

export interface MaintenanceJob {
  readonly kind: string;
  readonly lastRun?: MaintenanceLastRun | null;
  readonly running: boolean;
}

/** `GET /api/admin/health/storage` (storage.md 12.7). With S3 the store cannot tell its size: no `totalBytes` nor `freeBytes`. */
export interface StorageHealth {
  readonly blobStore: {
    readonly provider: string;
    readonly totalBytes?: number;
    readonly freeBytes?: number;
    readonly warn: boolean;
  };
  readonly maintenance: readonly MaintenanceJob[];
}

/** `GET /api/admin/health/ingest` (ingest.md 12.11). */
export interface IngestHealth {
  readonly staging: {
    readonly totalBytes: number;
    readonly freeBytes: number;
    readonly committedBytes: number;
    readonly warn: boolean;
  };
  readonly maintenance: readonly MaintenanceJob[];
}

export interface HealthRun {
  readonly runId: string;
  readonly state: string;
  readonly startedAt: string;
  readonly finishedAt?: string | null;
}

export interface HealthBackupJob {
  readonly jobId: string;
  readonly name: string;
  readonly enabled: boolean;
  readonly lastRun?: HealthRun | null;
  readonly lastSuccessfulRunAt?: string | null;
  readonly overdueSince?: string | null;
}

export interface HealthDevice {
  readonly deviceId: string;
  readonly deviceName: string;
  readonly platform: string;
  readonly status: 'active' | 'relink_required' | 'revoked';
  readonly userId: string;
  readonly userName: string;
  readonly lastContactAt?: string | null;
  readonly jobs: readonly HealthBackupJob[];
}

/** `GET /api/admin/health/backup` (backup.md 14.2). */
export interface BackupHealth {
  readonly devices: readonly HealthDevice[];
  readonly overdueJobs: number;
  readonly maintenance: readonly MaintenanceJob[];
}

/** `/api/admin/health/*`: the health panel, only for a superadmin. Each module answers its own part. */
@Injectable({ providedIn: 'root' })
export class HealthApi {
  private readonly http = inject(HttpClient);

  storage(): Observable<StorageHealth> {
    return this.http.get<StorageHealth>('/api/admin/health/storage');
  }

  ingest(): Observable<IngestHealth> {
    return this.http.get<IngestHealth>('/api/admin/health/ingest');
  }

  backup(): Observable<BackupHealth> {
    return this.http.get<BackupHealth>('/api/admin/health/backup');
  }
}
