import { DetailedError, type HttpStack, Upload, type UploadOptions } from 'tus-js-client';
import { Transfer, TransferRequest, TusUploader } from './tus-uploader';

const ENDPOINT = '/uploads';
/** Waits between retries (ADR-0030): after ten in a row without progress the transfer fails. */
const RETRY_DELAYS_MS = [1, 2, 4, 8, 16, 30, 30, 30, 30, 30].map((seconds) => seconds * 1000);

class Stopped extends Error {}
class NoSession extends Error {}

/**
 * One transfer. Each attempt is a new `Upload` of the library, which is never started again: a stopped one cannot
 * come back to life through a timer or a token still on its way, because nothing lets it send a request.
 */
class TusTransfer implements Transfer {
  private upload: Upload | null = null;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private attempt = 0;
  private generation = 0;
  private running = false;
  private url: string | null = null;
  private confirmed = 0;
  private refreshed = false;

  constructor(
    private readonly request: TransferRequest,
    private readonly server: TusServer,
    private readonly httpStack?: HttpStack,
  ) {}

  start(): void {
    if (this.running) return;
    this.running = true;
    this.attempt = 0;
    this.refreshed = false;
    this.send();
  }

  stop(): void {
    this.running = false;
    this.generation++;
    clearTimeout(this.timer);
    // Kept so that resuming continues the same resource.
    this.url ??= this.upload?.url ?? null;
    void this.upload?.abort();
    this.upload = null;
  }

  private send(): void {
    const generation = ++this.generation;
    const current = () => generation === this.generation;
    const { file, uploadId, mtime, chunkSize } = this.request;
    const options: UploadOptions = {
      // A resume has no endpoint: the library would answer any 4xx of its HEAD with a POST, also a final 410.
      ...(this.url ? { uploadUrl: this.atServer(this.url) } : { endpoint: this.server.baseUrl + ENDPOINT }),
      metadata: { uploadId, size: String(file.size), mtime },
      chunkSize,
      parallelUploads: 1,
      uploadDataDuringCreation: false,
      storeFingerprintForResuming: false,
      retryDelays: null,
      ...(this.httpStack ? { httpStack: this.httpStack } : {}),
      onBeforeRequest: async (req) => {
        const token = await this.request.accessToken();
        if (!current()) throw new Stopped();
        if (!token) throw new NoSession();
        // The URL of the resource comes from the server: the token only travels to it.
        if (this.isServer(req.getURL())) req.setHeader('Authorization', `Bearer ${token}`);
        // Past the service worker, which would swallow the upload progress. The Android app has none, and the CORS of
        // the server does not allow the header (identity.md section 14.2).
        if (!this.server.native) req.setHeader('ngsw-bypass', 'true');
      },
      onAfterResponse: (_req, res) => {
        const offset = Number(res.getHeader('Upload-Offset') ?? 0);
        if (current() && offset > this.confirmed) this.progressed(offset);
      },
      onProgress: (sent) => {
        if (current()) this.request.progress(sent);
      },
      onSuccess: () => {
        if (current()) this.finish();
      },
      onError: (error) => {
        if (!current()) return;
        this.url ??= upload.url;
        this.handle(error as DetailedError);
      },
    };
    const upload = new Upload(file, options);
    this.upload = upload;
    upload.start();
  }

  /** Relative to the server, not to the page: a `Location` may come without the origin. */
  private atServer(url: string): string {
    return this.server.baseUrl ? new URL(url, this.server.baseUrl).href : url;
  }

  private isServer(url: string): boolean {
    const server = new URL(this.server.baseUrl || location.origin);
    return new URL(url, server).origin === server.origin;
  }

  private progressed(offset: number): void {
    this.confirmed = offset;
    this.attempt = 0;
    this.refreshed = false;
    this.url ??= this.upload?.url ?? null;
  }

  private finish(): void {
    this.running = false;
    this.request.done();
  }

  private fail(status: number, code: string | null, resumable = false): void {
    this.running = false;
    this.request.failed({ status, code, resumable });
  }

  private retry(status: number, code: string | null, atLeastMs = 0): void {
    if (this.attempt >= RETRY_DELAYS_MS.length) return this.fail(status, code, true);
    this.timer = setTimeout(() => this.send(), Math.max(atLeastMs, RETRY_DELAYS_MS[this.attempt++]));
  }

  private handle(error: DetailedError): void {
    if (error.causingError instanceof NoSession) return this.withoutToken();
    const response = error.originalResponse;
    if (!response) {
      // The library could not even read the file: retrying would not change that.
      if (!error.originalRequest) return this.unreadable();
      return void this.noResponse();
    }
    const status = response.getStatus();
    const code = response.getHeader('Upload-Error') ?? null;
    const method = error.originalRequest.getMethod();
    if (status === 401) return this.refreshOnce();
    // Everything arrived and only the finalization failed: it is asked again, the bytes are not sent again.
    if (code === 'blob_unavailable') return this.finish();
    if (status === 404 && method !== 'POST') {
      this.url = null;
      this.confirmed = 0;
      return this.retry(status, code);
    }
    if (status === 409 && code === 'upload_in_progress') {
      this.url = response.getHeader('Location') ?? this.url;
      return this.retry(status, code);
    }
    if (status === 429 || status >= 500) {
      // 507 is the quota: final, not a passing fault of the server.
      if (status === 507) return this.fail(status, code);
      return this.retry(status, code, Number(response.getHeader('Retry-After') ?? 0) * 1000);
    }
    // 409 without a code is an offset mismatch; 423 a resource still locked by the cut request.
    if (status === 423 || (status === 409 && !code) || code === 'upload_finalizing') return this.retry(status, code);
    this.fail(status, code);
  }

  /** No token: the Session is over, or it could not be renewed just now (the server is restarting, no network). */
  private withoutToken(): void {
    if (!this.request.signedIn()) return this.fail(401, null);
    this.retry(401, null);
  }

  /**
   * A browser reads the file while it sends it, so a file that was moved, deleted or changed looks like a cut
   * connection: it is told apart by reading it.
   */
  private async noResponse(): Promise<void> {
    const generation = this.generation;
    const readable = await this.request.file
      .slice(0, 1)
      .arrayBuffer()
      .then(
        () => true,
        () => false,
      );
    if (generation !== this.generation) return;
    if (!readable) return this.unreadable();
    this.request.unreachable();
    this.retry(0, null);
  }

  private unreadable(): void {
    this.running = false;
    this.request.failed({ status: 0, code: null, resumable: false, unreadable: true });
  }

  private refreshOnce(): void {
    if (this.refreshed) return this.fail(401, null);
    this.refreshed = true;
    const generation = this.generation;
    void this.request.refresh().then((ok) => {
      if (generation !== this.generation) return;
      if (ok) return this.send();
      // A refresh that failed for now does not count as the one attempt.
      this.refreshed = false;
      this.withoutToken();
    });
  }
}

/** Where the uploads go: `baseUrl` is '' in the browser. */
export interface TusServer {
  readonly baseUrl: string;
  readonly native: boolean;
}

/** The only file that imports `tus-js-client` (ADR-0030). */
export class TusJsClientUploader implements TusUploader {
  constructor(
    readonly httpStack?: HttpStack,
    readonly server: TusServer = { baseUrl: '', native: false },
  ) {}

  create(request: TransferRequest): Transfer {
    return new TusTransfer(request, this.server, this.httpStack);
  }
}
