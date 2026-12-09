import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export interface GroupSummary {
  readonly id: string;
  readonly name: string;
  readonly managedByAdminUserId: string | null;
  readonly memberCount: number;
}

export interface GroupPage {
  readonly items: GroupSummary[];
  readonly nextCursor: string | null;
}

export interface GroupMember {
  readonly userId: string;
  readonly userName: string;
  readonly displayName: string;
}

export interface GroupDetail {
  readonly id: string;
  readonly name: string;
  readonly managedByAdminUserId: string | null;
  readonly members: GroupMember[];
}

const BASE = '/api/admin/groups';
const groupUrl = (id: string): string => `${BASE}/${encodeURIComponent(id)}`;

/** Group administration endpoints (authorization.md section 10.2). An admin only gets the groups they manage. */
@Injectable({ providedIn: 'root' })
export class GroupApi {
  private readonly http = inject(HttpClient);

  list(q?: string, cursor?: string | null): Observable<GroupPage> {
    let params = new HttpParams();
    const text = q?.trim();
    if (text) params = params.set('q', text);
    if (cursor) params = params.set('cursor', cursor);
    return this.http.get<GroupPage>(BASE, { params });
  }

  create(name: string, managedByAdminUserId?: string): Observable<GroupSummary> {
    return this.http.post<GroupSummary>(BASE, managedByAdminUserId ? { name, managedByAdminUserId } : { name });
  }

  get(id: string): Observable<GroupDetail> {
    return this.http.get<GroupDetail>(groupUrl(id));
  }

  rename(id: string, name: string): Observable<void> {
    return this.http.patch<void>(groupUrl(id), { name });
  }

  /** Without `confirm` the server answers `409 confirmation_required` (with `aceCount`) when the group has ACEs. */
  delete(id: string, confirm?: boolean): Observable<void> {
    return this.http.delete<void>(groupUrl(id), confirm ? { body: { confirm: true } } : {});
  }

  addMember(id: string, userId: string): Observable<void> {
    return this.http.put<void>(`${groupUrl(id)}/members/${encodeURIComponent(userId)}`, null);
  }

  removeMember(id: string, userId: string): Observable<void> {
    return this.http.delete<void>(`${groupUrl(id)}/members/${encodeURIComponent(userId)}`);
  }
}
