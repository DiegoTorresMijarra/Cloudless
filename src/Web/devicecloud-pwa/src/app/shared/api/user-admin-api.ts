import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { Role } from './identity-api';

/** `status` of a user as the API writes it (identity.md, issue 0025: lower case). */
export type UserStatus = 'pendingactivation' | 'active' | 'deactivated';

/** Item of `GET /api/admin/users`. `locked` is not in the contract of 0026 yet: shown only if the server sends it. */
export interface UserSummary {
  readonly id: string;
  readonly userName: string;
  readonly displayName: string;
  readonly role: Role;
  readonly status: UserStatus;
  readonly locked?: boolean;
}

/** `GET /api/admin/users/{id}`: never credential data. */
export interface UserDetail {
  readonly id: string;
  readonly userName: string;
  readonly displayName: string;
  readonly role: Role;
  readonly status: UserStatus;
  readonly locked: boolean;
  readonly lockoutEndsAt: string | null;
  readonly createdAt: string;
  readonly activatedAt: string | null;
  readonly createdByUserId: string | null;
  readonly activeDevices: number;
  readonly activeTokens: number;
}

export interface UserFilter {
  readonly role?: Role | '';
  readonly status?: UserStatus | '';
  readonly q?: string;
}

export interface CreateUserRequest {
  readonly userName: string;
  readonly displayName: string;
  readonly role: Role;
}

export interface CreateUserResponse {
  readonly user: UserSummary;
  readonly invitationUrl: string;
  readonly expiresAt: string;
}

export interface InvitationLink {
  readonly invitationUrl: string;
  readonly expiresAt: string;
}

export interface PasswordResetLink {
  readonly resetUrl: string;
  readonly expiresAt: string;
}

const BASE = '/api/admin/users';
const userUrl = (id: string): string => `${BASE}/${encodeURIComponent(id)}`;

/** User administration endpoints (identity.md section 10.4). The links they return are shown once and never kept. */
@Injectable({ providedIn: 'root' })
export class UserAdminApi {
  private readonly http = inject(HttpClient);

  list(filter: UserFilter = {}): Observable<UserSummary[]> {
    let params = new HttpParams();
    if (filter.role) params = params.set('role', filter.role);
    if (filter.status) params = params.set('status', filter.status);
    const q = filter.q?.trim();
    if (q) params = params.set('q', q);
    return this.http.get<UserSummary[]>(BASE, { params });
  }

  get(id: string): Observable<UserDetail> {
    return this.http.get<UserDetail>(userUrl(id));
  }

  create(request: CreateUserRequest): Observable<CreateUserResponse> {
    return this.http.post<CreateUserResponse>(BASE, request);
  }

  reissueInvitation(id: string): Observable<InvitationLink> {
    return this.http.post<InvitationLink>(`${userUrl(id)}/invitation`, null);
  }

  updateProfile(id: string, displayName: string): Observable<void> {
    return this.http.patch<void>(userUrl(id), { displayName });
  }

  changeRole(id: string, role: Role): Observable<void> {
    return this.http.put<void>(`${userUrl(id)}/role`, { role });
  }

  issuePasswordReset(id: string): Observable<PasswordResetLink> {
    return this.http.post<PasswordResetLink>(`${userUrl(id)}/password-reset`, null);
  }

  unlock(id: string): Observable<void> {
    return this.http.post<void>(`${userUrl(id)}/unlock`, null);
  }

  deactivate(id: string): Observable<void> {
    return this.http.post<void>(`${userUrl(id)}/deactivate`, null);
  }

  reactivate(id: string): Observable<void> {
    return this.http.post<void>(`${userUrl(id)}/reactivate`, null);
  }
}
