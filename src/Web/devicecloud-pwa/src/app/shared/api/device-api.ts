import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';

/** `status` of a Device in `GET /api/devices` (identity.md section 10.5). */
export type DeviceStatus = 'active' | 'relink_required' | 'revoked';

/** Item of `GET /api/devices`. `platform`: `android`, `windows` or `linux`. */
export interface DeviceSummary {
  readonly id: string;
  readonly userId: string;
  readonly name: string;
  readonly platform: string;
  readonly status: DeviceStatus;
  readonly linkedAt: string;
  readonly relinkedAt: string | null;
  readonly lastSeenAt: string | null;
  readonly revokedAt: string | null;
}

/** `201` of `POST /api/devices/link-codes`. The code exists only in this response and in the panel that shows it. */
export interface LinkCode {
  readonly code: string;
  readonly expiresAt: string;
  /** The Device it relinks (Q34), or null for a new Device. */
  readonly deviceId: string | null;
}

/** A link code plus the `Date` header of its response: the countdown measures from the server clock, not the local one. */
export interface IssuedLinkCode extends LinkCode {
  readonly serverDate: string | null;
}

export interface DeviceListOptions {
  /** Devices of another user (administration, regla provisional Q19). */
  readonly userId?: string;
  readonly includeRevoked?: boolean;
}

const BASE = '/api/devices';
const deviceUrl = (id: string): string => `${BASE}/${encodeURIComponent(id)}`;

/** Device endpoints (identity.md section 10.5). Codes are never stored: they go from the response to the screen. */
@Injectable({ providedIn: 'root' })
export class DeviceApi {
  private readonly http = inject(HttpClient);

  list(options: DeviceListOptions = {}): Observable<DeviceSummary[]> {
    let params = new HttpParams();
    if (options.userId) params = params.set('userId', options.userId);
    if (options.includeRevoked) params = params.set('includeRevoked', 'true');
    return this.http.get<DeviceSummary[]>(BASE, { params });
  }

  /** A code to link a new Device or, with `deviceId`, to relink that Device in `relink_required` (Q34). */
  issueLinkCode(deviceId?: string): Observable<IssuedLinkCode> {
    return this.http
      .post<LinkCode>(`${BASE}/link-codes`, deviceId ? { deviceId } : {}, { observe: 'response' })
      .pipe(
        map((response) => {
          const body = response.body!;
          return { code: body.code, expiresAt: body.expiresAt, deviceId: body.deviceId ?? null, serverDate: response.headers.get('Date') };
        }),
      );
  }

  rename(id: string, name: string): Observable<void> {
    return this.http.patch<void>(deviceUrl(id), { name });
  }

  /** Leaves an `active` Device in `relink_required` (Q69, issue 0135): no body, `204`. */
  forceRelink(id: string): Observable<void> {
    return this.http.post<void>(`${deviceUrl(id)}/force-relink`, null);
  }

  revoke(id: string): Observable<void> {
    return this.http.post<void>(`${deviceUrl(id)}/revoke`, null);
  }
}
