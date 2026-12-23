import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** A Space of `GET /api/admin/users/{id}/storage`. */
export interface UserSpaceStorage {
  readonly id: string;
  readonly name: string;
  readonly kind: 'personal' | 'shared';
  readonly usedBytes: number;
  readonly quotaBytes: number | null;
  readonly reservedBytes: number;
}

export interface UserStorage {
  readonly userId: string;
  readonly usedBytes: number;
  readonly quotaBytes: number | null;
  readonly percent: number | null;
  readonly reservedBytes: number;
  readonly spaces: readonly UserSpaceStorage[];
}

/** A quota reservation of an active Run (backup.md 14.1). An `orphan` one has no Run to cancel. */
export interface ActiveReservation {
  readonly runId: string;
  readonly jobId: string | null;
  readonly jobName: string | null;
  readonly deviceId: string | null;
  readonly deviceName: string | null;
  readonly userId: string;
  readonly userName: string | null;
  readonly spaceId: string;
  readonly spaceName: string;
  readonly runState: string;
  readonly startedAt: string | null;
  readonly lastActivityAt: string | null;
  readonly reservedBytes: number;
  readonly remainingBytes: number;
  readonly expiresAt: string;
}

export interface ActiveReservations {
  readonly items: readonly ActiveReservation[];
  readonly totals: { readonly remainingBytes: number };
}

/** The server takes at most one of the two; none means all. */
export type ReservationFilter = { readonly spaceId: string } | { readonly userId: string } | null;

const userUrl = (id: string) => `/api/admin/users/${encodeURIComponent(id)}`;

/** Quotas of users (storage.md 10) and the Runs that hold quota (backup.md 14.1). */
@Injectable({ providedIn: 'root' })
export class QuotaApi {
  private readonly http = inject(HttpClient);

  userStorage(userId: string): Observable<UserStorage> {
    return this.http.get<UserStorage>(`${userUrl(userId)}/storage`);
  }

  setUserQuota(userId: string, quotaBytes: number | null): Observable<void> {
    return this.http.put<void>(`${userUrl(userId)}/quota`, { quotaBytes });
  }

  activeReservations(filter: ReservationFilter): Observable<ActiveReservations> {
    let params = new HttpParams();
    if (filter) {
      params = 'spaceId' in filter ? params.set('spaceId', filter.spaceId) : params.set('userId', filter.userId);
    }
    return this.http.get<ActiveReservations>('/api/admin/backup/active-reservations', { params });
  }

  cancelRun(runId: string): Observable<void> {
    return this.http.post<void>(`/api/backup/runs/${encodeURIComponent(runId)}/cancel`, null);
  }
}
