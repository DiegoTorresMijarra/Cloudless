import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { GrantData, GrantNode } from '../grants/grant-scope';

/** One item of `GET /api/me/connections` (identity.md section 15.5). `displayName` is untrusted text. */
export interface Connection extends GrantData {
  readonly grantId: string;
  readonly client: { readonly clientId: string; readonly displayName: string; readonly redirectHost: string };
  readonly nodes: readonly GrantNode[];
  readonly createdAt: string;
  readonly updatedAt: string;
  /** Omitted by the server when the client was never used. */
  readonly lastUsedAt?: string | null;
  readonly activeSessions: number;
  readonly version: number;
}

export interface ConnectionUpdate {
  readonly scopeNodeIds: readonly string[];
  readonly scopeActions: readonly string[];
  readonly requireOutOfBandApproval: boolean;
}

const BASE = '/api/me/connections';

@Injectable({ providedIn: 'root' })
export class ConnectionsApi {
  private readonly http = inject(HttpClient);

  list(): Observable<Connection[]> {
    return this.http.get<Connection[]>(BASE);
  }

  update(grantId: string, version: number, body: ConnectionUpdate): Observable<{ version: number }> {
    return this.http.put<{ version: number }>(`${BASE}/${encodeURIComponent(grantId)}`, body, {
      headers: { 'If-Match': `"${version}"` },
    });
  }

  revoke(grantId: string): Observable<void> {
    return this.http.delete<void>(`${BASE}/${encodeURIComponent(grantId)}`);
  }
}
