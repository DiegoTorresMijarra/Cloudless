import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** Backup Jobs (backup.md 7.1). Only the owner manages them; `?userId=` is the read-only view of an admin. */
export type ScheduleKind = 'interval' | 'cron';
export type DeleteMode = 'keep' | 'propagate';
export type RunState = 'planning' | 'uploading' | 'completed' | 'completed_with_errors' | 'failed' | 'cancelled' | 'abandoned';

export interface JobFilters {
  readonly include: readonly string[] | null;
  readonly exclude: readonly string[] | null;
  readonly maxFileSizeBytes: number | null;
  readonly excludeHidden: boolean;
}

export interface JobSchedule {
  readonly kind: ScheduleKind;
  readonly intervalMinutes: number | null;
  readonly cron: string | null;
  readonly timeZone: string;
  readonly wifiOnly: boolean;
  readonly chargingOnly: boolean;
}

export interface JobSource {
  readonly name: string;
  /** Omitted by the server for anyone but the owner. */
  readonly clientPath?: string | null;
  readonly filters: JobFilters | null;
}

export interface LastRun {
  readonly runId: string;
  readonly state: RunState;
  readonly startedAt: string;
  readonly finishedAt: string | null;
}

export interface Job {
  readonly id: string;
  readonly deviceId: string;
  readonly name: string;
  readonly targetFolderId: string;
  readonly deviceRootNodeId: string;
  readonly deviceRootPath: string;
  readonly deviceRootReused: boolean;
  readonly sources: readonly JobSource[];
  readonly schedule: JobSchedule;
  readonly filters: JobFilters | null;
  readonly deleteMode: DeleteMode;
  readonly enabled: boolean;
  readonly runRequestedAt: string | null;
  readonly revision: number;
  readonly lastRun: LastRun | null;
  readonly overdueSince?: string | null;
  /** End of the last successful Run; null when there is none. A server without the field omits it. */
  readonly lastSuccessfulRunAt?: string | null;
}

export interface JobRequest {
  readonly deviceId: string;
  readonly name: string;
  readonly targetFolderId: string;
  readonly sources: readonly JobSource[];
  readonly schedule: JobSchedule;
  readonly filters: JobFilters | null;
  readonly deleteMode: DeleteMode;
  readonly enabled: boolean;
}

export interface RunStats {
  readonly seen: number;
  readonly unchanged: number;
  readonly linked: number;
  readonly uploaded: number;
  readonly uploadedBytes: number;
  readonly linkedBytes: number;
  readonly deleted: number;
  readonly deletionPending: number;
  readonly deletionNotFound: number;
  readonly errorsByCode: Readonly<Record<string, number>>;
  readonly warningsByCode: Readonly<Record<string, number>>;
  readonly skippedChanging: number;
  readonly notUploaded: number;
  readonly lateCommits: number;
}

export interface RunSummary {
  readonly id: string;
  readonly state: RunState;
  readonly startedAt: string;
  readonly finishedAt: string | null;
  readonly endReason: string | null;
  readonly stats: RunStats;
}

export interface RunPage {
  readonly items: readonly RunSummary[];
  readonly nextCursor: string | null;
}

export interface RunDetail {
  readonly id: string;
  readonly jobId: string;
  readonly state: RunState;
  readonly startedAt: string;
  /** Omitted by the server while the Run is active. */
  readonly finishedAt?: string | null;
  readonly endReason?: string | null;
  readonly stats: RunStats;
}

export interface RunIssue {
  readonly source: string;
  readonly path: string;
  readonly code: string;
  readonly severity: 'error' | 'warning';
}

export interface RunIssues {
  readonly items: readonly RunIssue[];
  readonly truncated: boolean;
}

/** The program the Device last reported with `DeviceCloud-Agent` (protocolo-backup.md 8.2). */
export interface DeviceBackupAgent {
  readonly product: string;
  readonly version: string;
  readonly os: string;
  readonly arch: string;
  readonly reportedAt: string;
}

export interface DeviceStatus {
  readonly lastContactAt: string | null;
  readonly jobs: readonly { readonly id: string; readonly overdueSince: string | null }[];
  readonly agent: DeviceBackupAgent | null;
  readonly protocolRejectedAt: string | null;
  readonly latestAgentVersion: string | null;
  readonly updateAvailable: boolean;
}

const pendingUrl = (id: string) => `/api/backup/pending-deletions/${encodeURIComponent(id)}`;
const BASE = '/api/backup/jobs';
const runUrl = (id: string): string => `/api/backup/runs/${encodeURIComponent(id)}`;
const jobUrl = (id: string): string => `${BASE}/${encodeURIComponent(id)}`;

/** A mass deletion retained for the owner to decide (backup.md 6.6, issue 0171). */
export interface PendingDeletion {
  readonly id: string;
  readonly state: 'pending' | 'confirmed' | 'rejected' | 'expired' | 'superseded';
  readonly fileCount: number;
  readonly createdAt: string;
  readonly expiresAt: string;
}

export interface PendingDeletionItem {
  readonly nodeId: string;
  readonly source: string;
  readonly path: string;
}

export interface PendingDeletionPage extends PendingDeletion {
  readonly items: readonly PendingDeletionItem[];
}

export interface SkippedDeletion {
  readonly nodeId: string;
  /** `outside_source`, `seen_by_later_run`, `denied`, `not_a_file` or `busy`. */
  readonly reason: string;
}

export interface ConfirmResult {
  readonly trashed: number;
  readonly skipped: readonly SkippedDeletion[];
}

/** What the owner configures of a Device (backup.md section 15.1). */
export interface DeviceSettings {
  readonly uploadBandwidthLimitBytesPerSecond: number | null;
  readonly version: number;
}

@Injectable({ providedIn: 'root' })
export class BackupApi {
  private readonly http = inject(HttpClient);

  jobs(deviceId: string, userId?: string): Observable<Job[]> {
    let params = new HttpParams().set('deviceId', deviceId);
    if (userId) params = params.set('userId', userId);
    return this.http.get<Job[]>(BASE, { params });
  }

  job(id: string): Observable<Job> {
    return this.http.get<Job>(jobUrl(id));
  }

  create(request: JobRequest): Observable<Job> {
    return this.http.post<Job>(BASE, request);
  }

  update(id: string, revision: number, request: JobRequest): Observable<Job> {
    return this.http.put<Job>(jobUrl(id), request, { headers: { 'If-Match': `"${revision}"` } });
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(jobUrl(id));
  }

  setEnabled(id: string, enabled: boolean): Observable<void> {
    return this.http.post<void>(`${jobUrl(id)}/${enabled ? 'enable' : 'disable'}`, null);
  }

  runNow(id: string): Observable<{ readonly runRequestedAt: string }> {
    return this.http.post<{ readonly runRequestedAt: string }>(`${jobUrl(id)}/run-now`, null);
  }

  runs(jobId: string, cursor?: string): Observable<RunPage> {
    const params = cursor ? new HttpParams().set('cursor', cursor) : new HttpParams();
    return this.http.get<RunPage>(`${jobUrl(jobId)}/runs`, { params });
  }

  run(id: string): Observable<RunDetail> {
    return this.http.get<RunDetail>(runUrl(id));
  }

  runIssues(id: string): Observable<RunIssues> {
    return this.http.get<RunIssues>(`${runUrl(id)}/issues`);
  }

  cancelRun(id: string): Observable<void> {
    return this.http.post<void>(`${runUrl(id)}/cancel`, null);
  }

  deviceStatus(deviceId: string): Observable<DeviceStatus> {
    return this.http.get<DeviceStatus>(`/api/backup/devices/${encodeURIComponent(deviceId)}/status`);
  }

  deviceSettings(deviceId: string): Observable<DeviceSettings> {
    return this.http.get<DeviceSettings>(`/api/backup/devices/${encodeURIComponent(deviceId)}/settings`);
  }

  /** Only the owner; `version` is the one read, sent as `If-Match`. */
  updateDeviceSettings(deviceId: string, uploadBandwidthLimitBytesPerSecond: number | null, version: number): Observable<unknown> {
    return this.http.put(
      `/api/backup/devices/${encodeURIComponent(deviceId)}/settings`,
      { uploadBandwidthLimitBytesPerSecond },
      { headers: { 'If-Match': `"${version}"` } },
    );
  }

  /** All the states: the caller keeps the pending one. Only the owner; anyone else gets 404 (Q83). */
  pendingDeletions(jobId: string): Observable<PendingDeletion[]> {
    return this.http.get<PendingDeletion[]>(`${jobUrl(jobId)}/pending-deletions`);
  }

  pendingDeletion(id: string, offset: number, limit: number): Observable<PendingDeletionPage> {
    const params = new HttpParams().set('offset', offset).set('limit', limit);
    return this.http.get<PendingDeletionPage>(pendingUrl(id), { params });
  }

  confirmPendingDeletion(id: string): Observable<ConfirmResult> {
    return this.http.post<ConfirmResult>(`${pendingUrl(id)}/confirm`, { confirm: true });
  }

  rejectPendingDeletion(id: string): Observable<void> {
    return this.http.post<void>(`${pendingUrl(id)}/reject`, null);
  }
}
