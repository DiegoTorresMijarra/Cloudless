import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** Filters of `GET /api/admin/audit`, with the server's parameter names (authorization.md section 8.4). */
export const AUDIT_FILTER_KEYS = [
  'from', 'to', 'action', 'principalType', 'principalId', 'nodeId', 'spaceId', 'targetId', 'targetCreatedBy', 'outcome',
] as const;

export type AuditFilterKey = (typeof AUDIT_FILTER_KEYS)[number];
export type AuditFilters = Partial<Record<AuditFilterKey, string>>;

export const AUDIT_PRINCIPAL_TYPES = ['User', 'Device', 'Token', 'Anonymous', 'System'] as const;
export const AUDIT_OUTCOMES = ['Succeeded', 'Failed', 'Denied'] as const;

export interface AuditPrincipal {
  readonly type: string;
  readonly id: string | null;
  readonly userId: string | null;
}

export interface AuditEntry {
  readonly id: string;
  readonly at: string;
  readonly lastAt: string | null;
  readonly repeatCount: number;
  readonly principal: AuditPrincipal;
  readonly action: string;
  readonly outcome: string;
  readonly nodeId: string | null;
  readonly spaceId: string | null;
  readonly targetId: string | null;
  readonly sourceAddress: string | null;
  readonly details: unknown;
}

export interface AuditPageResult {
  readonly items: readonly AuditEntry[];
  readonly nextCursor: string | null;
}

/** Audit query of `/api/admin/audit`. The server applies the scope of the caller. */
@Injectable({ providedIn: 'root' })
export class AuditApi {
  private readonly http = inject(HttpClient);

  list(filters: AuditFilters, cursor: string | null): Observable<AuditPageResult> {
    let params = new HttpParams();
    for (const key of AUDIT_FILTER_KEYS) {
      const value = filters[key];
      if (value) params = params.set(key, value);
    }
    if (cursor !== null) params = params.set('cursor', cursor);
    return this.http.get<AuditPageResult>('/api/admin/audit', { params });
  }
}
