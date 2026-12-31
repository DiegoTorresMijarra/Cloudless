import { HttpClient, HttpParams, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** REST contract of approvals.md section 10. Every text field is untrusted plain text. */
export type ApprovalStatus =
  | 'pending'
  | 'executing'
  | 'succeeded'
  | 'failed'
  | 'rejected'
  | 'cancelled'
  | 'expired'
  | 'interrupted';

export interface ApprovalRequester {
  readonly kind: string;
  readonly label: string;
  readonly clientId?: string | null;
}

export interface ApprovalOwner {
  readonly userName: string;
  readonly displayName: string;
}

export interface ApprovalListItem {
  readonly id: string;
  readonly operation: string;
  readonly status: ApprovalStatus;
  readonly summary: string;
  readonly requester: ApprovalRequester;
  readonly createdAt: string;
  readonly expiresAt: string;
  /** Only in `scope=all`. */
  readonly owner?: ApprovalOwner | null;
  readonly rejectedBySuperadmin?: boolean;
}

export interface ApprovalDetail extends ApprovalListItem {
  readonly aiText?: readonly { readonly label: string; readonly value: string }[] | null;
  readonly view: unknown;
  readonly viewHash: string;
  readonly paramsHash: string;
  readonly version: number;
  readonly similarInterrupted?: { readonly id: string; readonly at: string } | null;
  /** Public result of a succeeded operation; never a secret. */
  readonly result?: unknown;
  readonly failureCode?: string | null;
  readonly canDecide: boolean;
  readonly canReject: boolean;
  readonly requiresReauthentication: boolean;
  readonly decidedAt?: string | null;
  readonly decidedBy?: (ApprovalOwner & { readonly isSuperadmin: boolean }) | null;
}

export interface ApprovalOutcome {
  readonly status: ApprovalStatus;
  readonly failureCode?: string | null;
  /** Secrets only the approver sees, only in this answer. Never stored. */
  readonly shownOnce?: unknown;
}

export type ApprovalScope = 'mine' | 'all';

const BASE = '/api/approvals';

@Injectable({ providedIn: 'root' })
export class ApprovalsApi {
  private readonly http = inject(HttpClient);

  list(filter: { scope: ApprovalScope; status?: ApprovalStatus; cursor?: string }): Observable<{ items: ApprovalListItem[]; nextCursor: string | null }> {
    let params = new HttpParams().set('scope', filter.scope);
    if (filter.status) params = params.set('status', filter.status);
    if (filter.cursor) params = params.set('cursor', filter.cursor);
    return this.http.get<{ items: ApprovalListItem[]; nextCursor: string | null }>(BASE, { params });
  }

  summary(): Observable<{ pending: number; rejectedBySuperadmin: number }> {
    return this.http.get<{ pending: number; rejectedBySuperadmin: number }>(`${BASE}/summary`);
  }

  /** The whole response: its `Date` header is the clock the expiry is measured against. */
  get(id: string): Observable<HttpResponse<ApprovalDetail>> {
    return this.http.get<ApprovalDetail>(`${BASE}/${encodeURIComponent(id)}`, { observe: 'response' });
  }

  approve(id: string, version: number, body: { paramsHash: string; viewHash: string; reauthProof?: string }): Observable<ApprovalOutcome> {
    return this.http.post<ApprovalOutcome>(`${BASE}/${encodeURIComponent(id)}/approve`, body, { headers: ifMatch(version) });
  }

  /** A single-use proof, tied to this request (identity.md 15.10). The caller hands it to `approve` and forgets it. */
  reauthenticate(password: string, targetId: string): Observable<{ reauthProof: string; expiresAt: string }> {
    return this.http.post<{ reauthProof: string; expiresAt: string }>('/api/auth/reauthenticate', { password, purpose: 'approval', targetId });
  }

  /** The owner saw that the superadmin rejected it. Idempotent. */
  acknowledge(id: string): Observable<void> {
    return this.http.post<void>(`${BASE}/${encodeURIComponent(id)}/acknowledge`, null);
  }

  reject(id: string, version: number): Observable<void> {
    return this.http.post<void>(`${BASE}/${encodeURIComponent(id)}/reject`, null, { headers: ifMatch(version) });
  }
}

const ifMatch = (version: number) => ({ 'If-Match': `"${version}"` });
