import { HttpClient, HttpEvent } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** The product of the PC agent: the Android app is installed in another way (E7). */
export const PC_AGENT = 'devicecloud-agent-pc';
export const ANDROID_APP = 'devicecloud-android';

/** A package of the catalog (backup.md 15.3); `sha256` comes prefixed with `sha256:`. */
export interface AgentPackage {
  readonly product: string;
  readonly os: string;
  readonly arch: string;
  readonly kind: string;
  readonly fileName: string;
  readonly size: number;
  readonly sha256: string;
  readonly downloadUrl: string;
  readonly signatureUrl: string;
  /** Only the APK carries these; a catalog of an older server does not (backup.md section 16.2). */
  readonly androidVersionCode?: number | null;
  readonly androidMinSdk?: number | null;
  readonly signingCertificateSha256?: string | null;
}

export interface AgentReleaseCatalog {
  readonly version: string | null;
  readonly publishedAt: string | null;
  readonly packages: readonly AgentPackage[];
  /** `Agent:SigningPublicKey` of the server; null when it publishes none. */
  readonly signingPublicKey: string | null;
}

@Injectable({ providedIn: 'root' })
export class AgentReleaseApi {
  private readonly http = inject(HttpClient);

  catalog(): Observable<AgentReleaseCatalog> {
    return this.http.get<AgentReleaseCatalog>('/api/agent-releases');
  }

  /** With the bearer of the interceptor: no download ticket (backup.md 15.3). */
  download(url: string): Observable<HttpEvent<Blob>> {
    return this.http.get(url, { responseType: 'blob', observe: 'events', reportDownloadProgress: true });
  }
}
