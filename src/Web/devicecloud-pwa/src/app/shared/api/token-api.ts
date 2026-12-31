import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** `kind` of a Token (identity.md section 6.7): API key (`dc_ak_`) or AI token (`dc_ai_`). */
export type TokenKind = 'api_key' | 'ai';

/**
 * Actions a Token may carry: the ADR-0007 catalog without the sensitive ones (`share`, `admin` and `token.issue`), which
 * the server rejects with `forbidden_scope_action`.
 */
export const TOKEN_ACTIONS = ['read', 'write', 'delete', 'restore', 'move', 'history', 'backup.manage'] as const;
export type TokenAction = (typeof TOKEN_ACTIONS)[number];

/** Item of `GET /api/tokens`: never the secret. */
export interface TokenSummary {
  readonly id: string;
  readonly name: string;
  readonly kind: TokenKind;
  readonly prefix: string;
  readonly scopeNodeIds: readonly string[];
  readonly scopeActions: readonly string[];
  readonly createdAt: string;
  readonly expiresAt: string;
  readonly lastUsedAt: string | null;
  readonly revokedAt: string | null;
  /** AI tokens only (identity.md section 15.4). Absent: neither the label nor the action is shown. */
  readonly requireOutOfBandApproval?: boolean;
}

export interface IssueTokenRequest {
  readonly name: string;
  readonly kind: TokenKind;
  readonly scopeNodeIds: readonly string[];
  readonly scopeActions: readonly string[];
  readonly expiresAt: string;
  /** Sent for AI tokens only. */
  readonly requireOutOfBandApproval?: boolean;
}

/** `201` of `POST /api/tokens`. `token` is the complete secret: shown once in a dialog and never kept. */
export interface IssuedToken {
  readonly id: string;
  readonly name: string;
  readonly kind: TokenKind;
  readonly prefix: string;
  readonly token: string;
  readonly scopeNodeIds: readonly string[];
  readonly scopeActions: readonly string[];
  readonly createdAt: string;
  readonly expiresAt: string;
}

export interface TokenListOptions {
  /** Tokens of another user (administration, regla provisional Q19). */
  readonly ownerId?: string;
  readonly includeRevoked?: boolean;
}

const BASE = '/api/tokens';

/** Token endpoints (identity.md section 10.6). */
@Injectable({ providedIn: 'root' })
export class TokenApi {
  private readonly http = inject(HttpClient);

  list(options: TokenListOptions = {}): Observable<TokenSummary[]> {
    let params = new HttpParams();
    if (options.ownerId) params = params.set('ownerId', options.ownerId);
    if (options.includeRevoked) params = params.set('includeRevoked', 'true');
    return this.http.get<TokenSummary[]>(BASE, { params });
  }

  issue(request: IssueTokenRequest): Observable<IssuedToken> {
    return this.http.post<IssuedToken>(BASE, request);
  }

  setOutOfBandApproval(id: string, requireOutOfBandApproval: boolean): Observable<void> {
    return this.http.patch<void>(`${BASE}/${encodeURIComponent(id)}`, { requireOutOfBandApproval });
  }

  revoke(id: string): Observable<void> {
    return this.http.post<void>(`${BASE}/${encodeURIComponent(id)}/revoke`, null);
  }
}
