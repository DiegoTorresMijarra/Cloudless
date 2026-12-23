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

const BASE = '/api/backup/jobs';
const jobUrl = (id: string): string => `${BASE}/${encodeURIComponent(id)}`;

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
}
