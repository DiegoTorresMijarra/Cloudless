import { InjectionToken, inject } from '@angular/core';
import { SHELL } from '../../shared/native/shell';

export interface TransferFailure {
  /** HTTP status of the last answer, 0 when there was none. */
  readonly status: number;
  /** `Upload-Error` of the server, when it sent one. */
  readonly code: string | null;
  /** The automatic retries ran out: trying again can work, and continues from the confirmed offset. */
  readonly resumable: boolean;
  /** The local file could not be read: moved, deleted or changed since it was chosen. */
  unreadable?: boolean;
}

export interface TransferRequest {
  readonly uploadId: string;
  readonly file: Blob;
  readonly mtime: string;
  readonly chunkSize: number;
  /** Asked before every request; the transfer never keeps it. */
  accessToken(): Promise<string | null>;
  /** False once there is no Session: without a token and with one, it is worth trying again. */
  signedIn(): boolean;
  refresh(): Promise<boolean>;
  progress(sentBytes: number): void;
  /** Every byte is on the server (the finalization may still have failed). */
  done(): void;
  failed(failure: TransferFailure): void;
  /** A request got no answer. */
  unreachable(): void;
}

/** One file being sent. `stop` keeps the resource, `start` continues from the offset the server confirms. */
export interface Transfer {
  start(): void;
  stop(): void;
}

export interface TusUploader {
  create(request: TransferRequest): Transfer;
}

/** Loaded on the first upload, so `tus-js-client` stays out of the initial bundle. */
export const TUS_UPLOADER = new InjectionToken<() => Promise<TusUploader>>('TUS_UPLOADER', {
  providedIn: 'root',
  factory: () => {
    const shell = inject(SHELL);
    const server = { baseUrl: shell.apiBaseUrl, native: shell.native };
    return () => import('./tus-js-client-uploader').then((m) => new m.TusJsClientUploader(undefined, server));
  },
});
