import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';
import { API_BASE_URL, serverUrl } from './api-base-url';

/** A download ticket (storage.md section 12.4). Its `url` is a credential: never log or store it. */
export interface ContentTicket {
  readonly url: string;
  readonly disposition: 'inline' | 'attachment';
  readonly contentType: string;
  readonly expiresAt: string;
}

/** Who did something: a User, one of their Devices or one of their Tokens. Only ids. */
export interface Author {
  readonly type: 'user' | 'device' | 'token';
  readonly id: string;
  readonly userId: string;
}

/** Item of `GET /api/nodes/{id}/versions`, the newest first. */
export interface Version {
  readonly id: string;
  readonly size: number;
  readonly sourceMTime: string | null;
  readonly uploadedAt: string;
  readonly uploadedBy: Author | null;
  readonly deviceId: string | null;
  readonly isCurrent: boolean;
  readonly restoredFromVersionId: string | null;
}

export interface ZipTicket {
  readonly url: string;
  readonly fileCount: number;
  readonly totalBytes: number;
  readonly expiresAt: string;
}

const versionsUrl = (nodeId: string): string => `/api/nodes/${encodeURIComponent(nodeId)}/versions`;

@Injectable({ providedIn: 'root' })
export class ContentApi {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = inject(API_BASE_URL);

  /** Without `versionId`, of the current Version (`read`); an older one needs `history`. */
  ticket(nodeId: string, disposition: 'inline' | 'attachment', versionId?: string): Observable<ContentTicket> {
    const body = versionId ? { versionId, disposition } : { disposition };
    const request = this.http.post<ContentTicket>(`/api/nodes/${encodeURIComponent(nodeId)}/content-tickets`, body);
    return request.pipe(map((ticket) => this.atServer(ticket)));
  }

  versions(nodeId: string): Observable<Version[]> {
    return this.http.get<Version[]>(versionsUrl(nodeId));
  }

  /** The content of an older Version becomes a new current one. */
  restoreVersion(nodeId: string, versionId: string): Observable<{ versionId: string }> {
    return this.http.post<{ versionId: string }>(`${versionsUrl(nodeId)}/${encodeURIComponent(versionId)}/restore`, {});
  }

  /** Irreversible: the caller has asked before. */
  deleteVersion(nodeId: string, versionId: string): Observable<void> {
    return this.http.delete<void>(`${versionsUrl(nodeId)}/${encodeURIComponent(versionId)}`, { body: { confirm: true } });
  }

  zipTicket(nodeId: string): Observable<ZipTicket> {
    const request = this.http.post<ZipTicket>(`/api/nodes/${encodeURIComponent(nodeId)}/zip-tickets`, {});
    return request.pipe(map((ticket) => this.atServer(ticket)));
  }

  /** `HEAD` of a ticket URL: does not consume it, and tells an expired ticket from content that cannot be played. */
  probe(url: string): Observable<unknown> {
    return this.http.head(url, { responseType: 'blob' });
  }

  /** The URL of a ticket is relative to the server, not to the page. */
  private atServer<T extends { readonly url: string }>(ticket: T): T {
    return { ...ticket, url: serverUrl(this.baseUrl, ticket.url) };
  }
}
