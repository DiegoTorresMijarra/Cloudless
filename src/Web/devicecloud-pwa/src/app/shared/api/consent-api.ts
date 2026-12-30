import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ANONYMOUS_REQUEST } from './identity-api';

/** `200` of `GET /api/auth/consent/{requestId}`. `displayName` is chosen by the client: untrusted text. */
export interface ConsentRequest {
  readonly client: { readonly clientId: string; readonly displayName: string; readonly redirectHost: string };
  readonly scopes: readonly string[];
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

  decide(requestId: string, approve: boolean): Observable<{ readonly redirectUri: string }> {
    return this.http.post<{ readonly redirectUri: string }>(
      BASE,
      { requestId, approve },
      { context: anonymous(), headers: { [ANTIFORGERY_HEADER]: '1' } },
    );
  }
}

const anonymous = (): HttpContext => new HttpContext().set(ANONYMOUS_REQUEST, true);
