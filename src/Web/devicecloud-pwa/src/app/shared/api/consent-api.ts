import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { GrantData } from '../grants/grant-scope';
import { ANONYMOUS_REQUEST } from './identity-api';

/** `200` of `GET /api/auth/consent/{requestId}`. `displayName` is chosen by the client: untrusted text. */
export interface ConsentRequest {
  /** Whose account gets the access: the one of the login cookie. */
  readonly user: { readonly id: string; readonly userName: string };
  readonly client: {
    readonly clientId: string;
    readonly displayName: string;
    readonly redirectHost: string;
    readonly registeredBy?: { readonly userName: string; readonly displayName: string };
    readonly registeredAt: string;
  };
  readonly scopes: readonly string[];
  readonly resource?: string;
  readonly existingGrant?: GrantData & { readonly version: number };
}

export interface ConsentDecision {
  readonly requestId: string;
  readonly approve: boolean;
  readonly scopeNodeIds: readonly string[];
  readonly scopeActions: readonly string[];
  readonly requireOutOfBandApproval?: boolean;
  /** Version of the grant in force the scope was chosen over. */
  readonly ifMatch?: number;
}

/** The server only asks for the header to be present: a cross-origin page cannot send it (identity.md section 6.8). */
const ANTIFORGERY_HEADER = 'X-DC-Antiforgery';

const BASE = '/api/auth/consent';

/**
 * Consent of an authorization request (identity.md section 6.8). It is authenticated by the login cookie, never by the
 * access token of the PWA: a 401 here must not start or refresh a Session, hence `ANONYMOUS_REQUEST`.
 */
@Injectable({ providedIn: 'root' })
export class ConsentApi {
  private readonly http = inject(HttpClient);

  get(requestId: string): Observable<ConsentRequest> {
    return this.http.get<ConsentRequest>(`${BASE}/${encodeURIComponent(requestId)}`, { context: anonymous() });
  }

  decide(decision: ConsentDecision): Observable<{ readonly redirectUri: string }> {
    return this.http.post<{ readonly redirectUri: string }>(
      BASE,
      decision,
      { context: anonymous(), headers: { [ANTIFORGERY_HEADER]: '1' } },
    );
  }
}

const anonymous = (): HttpContext => new HttpContext().set(ANONYMOUS_REQUEST, true);
