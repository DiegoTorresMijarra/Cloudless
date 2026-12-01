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

/** User administration endpoints (identity.md section 10.4). The links they return are shown once and never kept. */
@Injectable({ providedIn: 'root' })
export class UserAdminApi {
  private readonly http = inject(HttpClient);

  list(_filter: UserFilter = {}): Observable<UserSummary[]> {
    return this.http.get<UserSummary[]>('/todo');
  }

  get(_id: string): Observable<UserDetail> {
    return this.http.get<UserDetail>('/todo');
  }

  create(_request: CreateUserRequest): Observable<CreateUserResponse> {
    return this.http.get<CreateUserResponse>('/todo');
  }

  reissueInvitation(_id: string): Observable<InvitationLink> {
    return this.http.get<InvitationLink>('/todo');
  }

  updateProfile(_id: string, _displayName: string): Observable<void> {
    return this.http.get<void>('/todo');
  }

  changeRole(_id: string, _role: Role): Observable<void> {
    return this.http.get<void>('/todo');
  }

  issuePasswordReset(_id: string): Observable<PasswordResetLink> {
    return this.http.get<PasswordResetLink>('/todo');
  }

  unlock(_id: string): Observable<void> {
    return this.http.get<void>('/todo');
  }

  deactivate(_id: string): Observable<void> {
    return this.http.get<void>('/todo');
  }

  reactivate(_id: string): Observable<void> {
    return this.http.get<void>('/todo');
  }
}

// Used by the implementation.
void HttpParams;
