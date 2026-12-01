import { HttpClient, HttpContext, HttpContextToken } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/**
 * Marks a request that must go without bearer and must not trigger the refresh-and-retry of the auth interceptor
 * (anonymous endpoints, and the login itself, whose 401 means wrong credentials).
 */
export const ANONYMOUS_REQUEST = new HttpContextToken<boolean>(() => false);

const anonymous = (): { context: HttpContext } => ({ context: new HttpContext().set(ANONYMOUS_REQUEST, true) });

export type Role = 'user' | 'admin' | 'superadmin';

export interface Me {
  readonly id: string;
  readonly userName: string;
  readonly displayName: string;
  readonly role: Role;
  readonly principalType: string;
}

export type SessionKind = 'pwa' | 'device' | 'oauth_client';

export interface OwnSession {
  readonly id: string;
  readonly kind: SessionKind;
  readonly clientId: string;
  readonly deviceId?: string | null;
  readonly createdAt: string;
  readonly lastUsedAt: string | null;
  readonly current: boolean;
}

export type InvitationPurpose = 'activation' | 'password_reset';

export interface InvitationInfo {
  readonly userName: string;
  readonly displayName: string;
  readonly purpose: InvitationPurpose;
  readonly expiresAt: string;
}

export interface CompleteSetupRequest {
  readonly installationCode: string;
  readonly userName: string;
  readonly displayName: string;
  readonly password: string;
}

/** Identity endpoints used by the PWA (docs/modules/identity.md section 9). The only place that calls them. */
@Injectable({ providedIn: 'root' })
export class IdentityApi {
  private readonly http = inject(HttpClient);

  setupStatus(): Observable<{ setupRequired: boolean }> {
    return this.http.get<{ setupRequired: boolean }>('/api/setup/status', anonymous());
  }

  completeSetup(request: CompleteSetupRequest): Observable<{ userId: string }> {
    return this.http.post<{ userId: string }>('/api/setup', request, anonymous());
  }

  /** Signs in with the login cookie `__Host-dc.auth` that only `/connect/authorize` reads. */
  login(userName: string, password: string): Observable<void> {
    return this.http.post<void>('/api/auth/login', { userName, password }, anonymous());
  }

  logout(): Observable<void> {
    return this.http.post<void>('/api/auth/logout', null);
  }

  me(): Observable<Me> {
    return this.http.get<Me>('/api/me');
  }

  sessions(): Observable<OwnSession[]> {
    return this.http.get<OwnSession[]>('/api/me/sessions');
  }

  revokeSession(id: string): Observable<void> {
    return this.http.delete<void>(`/api/me/sessions/${encodeURIComponent(id)}`);
  }

  changePassword(currentPassword: string, newPassword: string): Observable<void> {
    return this.http.post<void>('/api/me/password', { currentPassword, newPassword });
  }

  inspectInvitation(token: string): Observable<InvitationInfo> {
    return this.http.post<InvitationInfo>('/api/invitations/inspect', { token }, anonymous());
  }

  acceptInvitation(token: string, password: string): Observable<void> {
    return this.http.post<void>('/api/invitations/accept', { token, password }, anonymous());
  }
}
