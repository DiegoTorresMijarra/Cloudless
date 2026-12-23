import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** A download ticket (storage.md section 12.4). Its `url` is a credential: never log or store it. */
export interface ContentTicket {
  readonly url: string;
  readonly disposition: 'inline' | 'attachment';
  readonly contentType: string;
  readonly expiresAt: string;
}

export interface ZipTicket {
  readonly url: string;
  readonly fileCount: number;
  readonly totalBytes: number;
  readonly expiresAt: string;
}

@Injectable({ providedIn: 'root' })
export class ContentApi {
  private readonly http = inject(HttpClient);

  ticket(nodeId: string, disposition: 'inline' | 'attachment'): Observable<ContentTicket> {
    return this.http.post<ContentTicket>(`/api/nodes/${encodeURIComponent(nodeId)}/content-tickets`, { disposition });
  }

  zipTicket(nodeId: string): Observable<ZipTicket> {
    return this.http.post<ZipTicket>(`/api/nodes/${encodeURIComponent(nodeId)}/zip-tickets`, {});
  }

  /** `HEAD` of a ticket URL: does not consume it, and tells an expired ticket from content that cannot be played. */
  probe(url: string): Observable<unknown> {
    return this.http.head(url, { responseType: 'blob' });
  }
}
