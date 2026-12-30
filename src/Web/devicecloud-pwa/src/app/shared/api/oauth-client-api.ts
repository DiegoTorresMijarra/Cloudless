import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export type OAuthClientKind = 'first_party_pwa' | 'first_party_agent' | 'third_party';

/** Item of `GET /api/admin/oauth-clients`. `createdAt` is `null` for the clients of Device Cloud. */
export type OAuthClientType = 'public' | 'confidential';

export interface OAuthClient {
  readonly clientType: OAuthClientType;
  /** Of the registration or the last rotation; only for a confidential client. */
  readonly secretRotatedAt?: string | null;
  readonly clientId: string;
  readonly displayName: string;
  readonly kind: OAuthClientKind;
  readonly redirectUris: readonly string[];
  readonly allowedScopes: readonly string[];
  readonly createdAt: string | null;
  readonly disabledAt: string | null;
}

export interface OAuthClientData {
  /** Only at registration: the server refuses it on an edit (`client_type_immutable`). */
  readonly clientType?: OAuthClientType;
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

  create(
    data: OAuthClientData,
  ): Observable<{ readonly clientId: string; readonly clientSecret?: string }> {
    return this.http.post<{ readonly clientId: string; readonly clientSecret?: string }>(
      BASE,
      data,
    );
  }

  update(clientId: string, data: OAuthClientData): Observable<void> {
    return this.http.patch<void>(`${BASE}/${encodeURIComponent(clientId)}`, data);
  }

  /** The previous secret stops working at once and the Sessions of the client are revoked. */
  rotateSecret(
    clientId: string,
  ): Observable<{ readonly clientSecret: string; readonly rotatedAt: string }> {
    return this.http.post<{ readonly clientSecret: string; readonly rotatedAt: string }>(
      `${BASE}/${encodeURIComponent(clientId)}/secret`,
      null,
    );
  }

  disable(clientId: string): Observable<void> {
    return this.http.post<void>(`${BASE}/${encodeURIComponent(clientId)}/disable`, null);
  }
}
