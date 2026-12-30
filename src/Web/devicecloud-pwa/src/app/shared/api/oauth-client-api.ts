import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export type OAuthClientKind = 'first_party_pwa' | 'first_party_agent' | 'third_party';

/** Item of `GET /api/admin/oauth-clients`. `createdAt` is `null` for the clients of Device Cloud. */
export interface OAuthClient {
  readonly clientId: string;
  readonly displayName: string;
  readonly kind: OAuthClientKind;
  readonly redirectUris: readonly string[];
  readonly allowedScopes: readonly string[];
  readonly createdAt: string | null;
  readonly disabledAt: string | null;
}

export interface OAuthClientData {
  readonly displayName: string;
  readonly redirectUris: readonly string[];
  readonly allowedScopes: readonly string[];
}

const BASE = '/api/admin/oauth-clients';

/** Administration of OAuth clients, only for a superadmin (identity.md section 10.7). */
@Injectable({ providedIn: 'root' })
export class OAuthClientApi {
  private readonly http = inject(HttpClient);

  list(): Observable<OAuthClient[]> {
    return this.http.get<OAuthClient[]>(BASE);
  }

  create(data: OAuthClientData): Observable<{ readonly clientId: string }> {
    return this.http.post<{ readonly clientId: string }>(BASE, data);
  }

  update(clientId: string, data: OAuthClientData): Observable<void> {
    return this.http.patch<void>(`${BASE}/${encodeURIComponent(clientId)}`, data);
  }

  disable(clientId: string): Observable<void> {
    return this.http.post<void>(`${BASE}/${encodeURIComponent(clientId)}/disable`, null);
  }
}
