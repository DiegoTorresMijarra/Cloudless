import { LiveAnnouncer } from '@angular/cdk/a11y';
import { HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import { Observable, Subject, firstValueFrom, retry, throwError, timer } from 'rxjs';
import { UploadApi, UploadLimits, UploadStatus } from '../../shared/api/upload-api';
import { AuthService } from '../auth/auth.service';
import { ConnectivityService } from '../connectivity/connectivity.service';
import { ApiError, isNoResponse, toApiError } from '../http/api-error';
import { NamePolicy } from './conflicts';
import { TUS_UPLOADER, Transfer, TransferFailure } from './tus-uploader';
import { fileTooLarge, invalidName, quotaMessage, unreadableFile, uploadMessage, waitingForConnection } from './upload-messages';

export type UploadPhase = 'pending' | 'queued' | 'uploading' | 'finishing' | 'done' | 'failed' | 'conflict';
export type UploadDisplayState = UploadPhase | 'paused' | 'offline';

export interface UploadItem {
  readonly key: string;
  readonly parentId: string;
  readonly name: string;
  readonly size: number;
  readonly sent: number;
  readonly state: UploadDisplayState;
  readonly message: string | null;
  readonly canRetry: boolean;
  readonly finalName: string | null;
}

export interface UploadSummary {
  readonly total: number;
  readonly done: number;
  readonly failed: number;
  readonly cancelled: number;
  /** Left out on purpose: skipped or not decided in the conflict dialog. */
  readonly skipped: number;
  readonly totalBytes: number;
  readonly sentBytes: number;
  readonly bytesPerSecond: number | null;
  readonly secondsLeft: number | null;
}

/** What retrying a failed item does. */
type Retry = 'register' | 'transfer' | 'finalize';

interface Entry {
  readonly key: string;
  readonly parentId: string;
  /** Path relative to the folder. */
  readonly name: string;
  readonly file: File;
  namePolicy: NamePolicy;
  phase: UploadPhase;
  paused: boolean;
  sent: number;
  message: string | null;
  retry: Retry | null;
  finalName: string | null;
  batchId?: string;
  uploadId?: string;
  transfer?: Transfer;
  /** Saving it got no response: it is asked again when the connection is back. */
  unsaved?: boolean;
}

/** A file to upload under `path` (relative to the folder) with the policy decided for its name. */
export interface UploadRequest {
  readonly file: File;
  readonly path: string;
  readonly namePolicy: NamePolicy;
}

const MAX_CONCURRENT = 3;
const CHUNK_BYTES = 8 * 1024 * 1024;
const REGISTER_ATTEMPTS = 5;
const STATUS_ATTEMPTS = 8;
/** Files per registration: how far ahead of the transfers the queue registers. */
const REGISTER_AHEAD = 100;
/** Wait after a `429` without `Retry-After`. */
const BUSY_SECONDS = 5;
const SPEED_WINDOW_MS = 10_000;
const ACTIVE: readonly UploadPhase[] = ['pending', 'queued', 'uploading', 'finishing'];

/**
 * The upload queue of the tab: it outlives the pages that add files to it (pwa.md section 5.2). Entries are mutated
 * in place and `changed()` publishes a new view of them.
 */
@Injectable({ providedIn: 'root' })
export class UploadQueue {
  private readonly api = inject(UploadApi);
  private readonly auth = inject(AuthService);
  private readonly connectivity = inject(ConnectivityService);
  private readonly announcer = inject(LiveAnnouncer);
  private readonly loadUploader = inject(TUS_UPLOADER);

  private entries: Entry[] = [];
  private readonly version = signal(0);
  private cancelled = 0;
  private skipped = 0;
  private limits: Promise<UploadLimits> | null = null;
  private maxConcurrent = MAX_CONCURRENT;
  private chunkSize = CHUNK_BYTES;
  private samples: { at: number; bytes: number }[] = [];
  private sentTotal = 0;
  private busy = false;
  private nextKey = 0;
  private batchSize = REGISTER_AHEAD;
  private registering = false;
  /** The view of each entry, kept while it does not change so that rows are not redrawn. */
  private readonly views = new WeakMap<Entry, UploadItem>();
  private owner: string | null = null;

  readonly items = computed<readonly UploadItem[]>(() => {
    this.version();
    const online = this.connectivity.online();
    return this.entries.map((e) => this.view(e, online));
  });

  readonly summary = computed<UploadSummary>(() => {
    const items = this.items();
    const counted = items.filter((i) => i.state !== 'failed' && i.state !== 'conflict');
    const totalBytes = sum(counted.map((i) => i.size));
    const sentBytes = sum(counted.map((i) => i.sent));
    const speed = this.speed();
    return {
      total: items.length,
      done: items.filter((i) => i.state === 'done').length,
      failed: items.filter((i) => i.state === 'failed' || i.state === 'conflict').length,
      cancelled: this.cancelled,
      skipped: this.skipped,
      totalBytes,
      sentBytes,
      bytesPerSecond: speed,
      secondsLeft: speed ? Math.ceil((totalBytes - sentBytes) / speed) : null,
    };
  });

  /** Folder that received a new Version. */
  readonly completed = new Subject<string>();
  /** «Cancelar todo», so that what is still being analysed stops too. */
  readonly cancellations = new Subject<void>();

  private readonly warn = (event: BeforeUnloadEvent) => event.preventDefault();

  constructor() {
    inject(DestroyRef).onDestroy(() => window.removeEventListener('beforeunload', this.warn));
    // The queue belongs to a Session: signing out, or another user, empties it.
    effect(() => {
      const user = this.auth.user()?.id ?? null;
      untracked(() => {
        if (this.owner !== null && user !== this.owner) this.reset();
        this.owner = user;
      });
    });
    effect(() => {
      const online = this.connectivity.online();
      untracked(() => {
        if (!online) this.entries.filter((e) => e.phase === 'uploading').forEach((e) => this.hold(e));
        this.changed();
      });
    });
  }

  private view(e: Entry, online: boolean): UploadItem {
    const state = displayState(e, online);
    const canRetry = e.retry !== null;
    const waiting = !online && (state === 'offline' || state === 'finishing');
    const message = waiting ? waitingForConnection() : e.message;
    const last = this.views.get(e);
    if (last && last.state === state && last.sent === e.sent && last.message === message && last.canRetry === canRetry && last.finalName === e.finalName) {
      return last;
    }
    const { key, parentId, name, sent, finalName } = e;
    const view = { key, parentId, name, size: e.file.size, sent, state, message, canRetry, finalName };
    this.views.set(e, view);
    return view;
  }

  /** Counts files that will not be uploaded. */
  skip(count: number): void {
    this.owner ??= this.auth.user()?.id ?? null;
    this.skipped += count;
    void this.announcer.announce(count === 1 ? $localize`1 fichero omitido` : $localize`${count}:count: ficheros omitidos`);
    this.changed();
  }

  /** A path that could not be prepared, such as a folder whose name a file has. */
  fail(parentId: string, path: string, code: string | null, status: number, message = uploadMessage(code, status)): void {
    this.owner ??= this.auth.user()?.id ?? null;
    const entry = this.entry(parentId, { file: new File([], path), path, namePolicy: 'FailIfExists' });
    this.entries.push(Object.assign(entry, { phase: 'failed' as const, message }));
    void this.announcer.announce($localize`${entry.name}:name:: ${message}:message:`);
    this.changed();
  }

  /** Removes a conflicted entry the user chose not to upload. */
  drop(key: string): void {
    const entry = this.find(key);
    if (!entry) return;
    if (entry.uploadId) this.ignore(this.api.cancel(entry.uploadId));
    this.entries = this.entries.filter((e) => e !== entry);
    this.skipped++;
    this.changed();
  }

  add(parentId: string, files: readonly (File | UploadRequest)[]): void {
    if (files.length === 0) return;
    this.owner ??= this.auth.user()?.id ?? null;
    const added = files.map((f) =>
      this.entry(parentId, f instanceof File ? { file: f, path: f.name, namePolicy: 'FailIfExists' } : f),
    );
    this.entries.push(...added);
    void this.announcer.announce(added.length === 1 ? $localize`Subiendo 1 fichero` : $localize`Subiendo ${added.length}:count: ficheros`);
    this.changed();
  }

  private entry(parentId: string, { file, path, namePolicy }: UploadRequest): Entry {
    return {
      key: `upload-${++this.nextKey}`,
      parentId,
      name: path.normalize('NFC'),
      file,
      namePolicy,
      phase: 'pending',
      paused: false,
      sent: 0,
      message: null,
      retry: null,
      finalName: null,
    };
  }

  pause(key: string): void {
    this.update(key, (e) => {
      if (!ACTIVE.includes(e.phase) || e.phase === 'finishing') return;
      e.paused = true;
      if (e.phase === 'uploading') this.hold(e);
    });
  }

  resume(key: string): void {
    this.update(key, (e) => (e.paused = false));
  }

  cancel(key: string): void {
    const entry = this.find(key);
    if (!entry) return;
    this.discard(entry);
    if (entry.uploadId && entry.phase !== 'done') this.ignore(this.api.cancel(entry.uploadId));
    this.changed();
  }

  retry(key: string, namePolicy?: NamePolicy): void {
    const entry = this.find(key);
    if (!entry?.retry) return;
    if (namePolicy) entry.namePolicy = namePolicy;
    const retry = entry.retry;
    Object.assign(entry, { retry: null, message: null, paused: false });
    if (retry === 'transfer') entry.phase = 'queued';
    else if (retry === 'finalize') void this.finish(entry);
    else {
      // Registering again starts a new upload: the one that failed must not keep its quota.
      if (entry.uploadId) this.ignore(this.api.cancel(entry.uploadId));
      Object.assign(entry, { phase: 'pending', sent: 0, uploadId: undefined, batchId: undefined, transfer: undefined });
    }
    this.changed();
  }

  pauseAll(): void {
    this.entries.forEach((e) => this.pause(e.key));
  }

  resumeAll(): void {
    this.entries.forEach((e) => (e.paused = false));
    this.changed();
  }

  /** Whole batches are cancelled at once; finished and failed files stay until they are cleared. */
  cancelAll(): void {
    // Also the ones that stopped with a resource on the server that could still be resumed.
    const pending = this.entries.filter((e) => ACTIVE.includes(e.phase) || e.retry === 'transfer' || e.retry === 'finalize');
    const batches = new Set<string>();
    for (const entry of pending) {
      this.discard(entry);
      if (entry.batchId) batches.add(entry.batchId);
    }
    batches.forEach((id) => this.ignore(this.api.cancelBatch(id)));
    this.changed();
    this.cancellations.next();
  }

  clearFinished(): void {
    // What failed may still hold quota on the server.
    for (const e of this.entries) if (e.uploadId && (e.phase === 'failed' || e.phase === 'conflict')) this.ignore(this.api.cancel(e.uploadId));
    this.entries = this.entries.filter((e) => ACTIVE.includes(e.phase));
    this.cancelled = 0;
    this.skipped = 0;
    this.changed();
  }

  private reset(): void {
    this.entries.forEach((e) => e.transfer?.stop());
    this.entries = [];
    this.cancelled = 0;
    this.skipped = 0;
    this.limits = null;
    this.busy = false;
    this.changed();
  }

  private discard(entry: Entry): void {
    entry.transfer?.stop();
    this.entries = this.entries.filter((e) => e !== entry);
    // Removing a finished or failed line is not cancelling.
    if (ACTIVE.includes(entry.phase)) this.cancelled++;
  }

  private find(key: string): Entry | undefined {
    return this.entries.find((e) => e.key === key);
  }

  private has(entry: Entry): boolean {
    return this.entries.includes(entry);
  }

  private update(key: string, change: (entry: Entry) => void): void {
    const entry = this.find(key);
    if (!entry) return;
    change(entry);
    this.changed();
  }

  /** Stops the transfer and leaves the entry waiting for its turn. */
  private hold(entry: Entry): void {
    entry.transfer?.stop();
    entry.phase = 'queued';
  }

  private changed(): void {
    this.pump();
    this.version.update((v) => v + 1);
    this.watch();
    if (this.needsRegistration()) void this.register();
  }

  private pump(): void {
    if (!this.connectivity.online()) return;
    const unsaved = this.entries.filter((e) => e.unsaved);
    // All cleared first: finish() pumps again.
    unsaved.forEach((e) => (e.unsaved = false));
    unsaved.forEach((e) => void this.finish(e));
    let running = this.entries.filter((e) => e.phase === 'uploading' || e.phase === 'finishing').length;
    for (const entry of this.entries) {
      if (running >= this.maxConcurrent) return;
      if (entry.phase !== 'queued' || entry.paused) continue;
      entry.phase = 'uploading';
      running++;
      void this.transfer(entry);
    }
  }

  private watch(): void {
    const active = this.entries.some((e) => ACTIVE.includes(e.phase));
    if (active) window.addEventListener('beforeunload', this.warn);
    else window.removeEventListener('beforeunload', this.warn);
    if (!active && this.busy && this.entries.length > 0) this.announceEnd();
    this.busy = active;
  }

  private announceEnd(): void {
    const done = this.entries.filter((e) => e.phase === 'done').length;
    const failed = this.entries.length - done;
    const uploaded = done === 1 ? $localize`1 fichero subido` : $localize`${done}:count: ficheros subidos`;
    void this.announcer.announce(failed ? $localize`${uploaded}:uploaded:, ${failed}:failed: con errores` : uploaded);
  }

  private loadLimits(): Promise<UploadLimits> {
    this.limits ??= firstValueFrom(this.api.limits()).catch((error: unknown) => {
      this.limits = null;
      throw error;
    });
    return this.limits;
  }

  private toRegister(): Entry[] {
    return this.entries.filter((e) => e.phase === 'pending' && !e.paused);
  }

  /** There are files to register and few registered ones waiting for their turn. */
  private needsRegistration(): boolean {
    if (this.registering || !this.connectivity.online() || !this.entries.some((e) => e.phase === 'pending' && !e.paused)) return false;
    return this.entries.filter((e) => e.phase === 'queued' && !e.paused).length < this.batchSize;
  }

  /**
   * Registers one batch after another while the transfers keep up with them: the server limits the uploads a user
   * may have registered and unfinished.
   */
  private async register(): Promise<void> {
    this.registering = true;
    try {
      let limits: UploadLimits;
      try {
        limits = await this.loadLimits();
      } catch (error) {
        // Without a response the files stay pending: the queue goes on when the connection is back.
        if (!this.noResponse(error)) this.rejectBatch(this.toRegister(), toApiError(error as HttpErrorResponse));
        return;
      }
      this.maxConcurrent = Math.max(1, Math.min(MAX_CONCURRENT, limits.maxConcurrentPatches));
      this.chunkSize = Math.min(limits.maxPatchBytes, CHUNK_BYTES);
      this.batchSize = Math.max(1, Math.min(REGISTER_AHEAD, limits.maxBatchItems));
      for (const entry of this.entries.filter((e) => e.phase === 'pending')) {
        const message = !entry.name.split('/').every(isValidName) ? invalidName() : entry.file.size > limits.maxFileBytes ? fileTooLarge() : null;
        if (message) Object.assign(entry, { phase: 'failed', message });
      }
      const pending = this.toRegister();
      const batch = pending.filter((e) => e.parentId === pending[0].parentId).slice(0, this.batchSize);
      if (batch.length > 0) await this.registerBatch(batch);
    } finally {
      this.registering = false;
    }
    // Starts the next batch when it is due.
    this.changed();
  }

  /** A `429` is the server asking to wait, however long: it is not a failure of the files. */
  private async registerBatch(batch: Entry[]): Promise<void> {
    for (let attempt = 1; ; ) {
      const pending = batch.filter((e) => this.has(e) && e.phase === 'pending' && !e.paused);
      if (pending.length === 0 || !this.connectivity.online()) return;
      try {
        const registered = await firstValueFrom(
          this.api.register(
            pending[0].parentId,
            pending.map((e) => ({
              clientKey: e.key,
              relativePath: e.name,
              size: e.file.size,
              mtime: new Date(e.file.lastModified).toISOString(),
              namePolicy: e.namePolicy,
            })),
          ),
        );
        for (const item of registered.items) {
          const entry = pending.find((e) => e.key === item.clientKey);
          if (!entry) continue;
          // Cancelled (or signed out) while the answer was on its way.
          if (!this.has(entry)) {
            if (item.uploadId) this.ignore(this.api.cancel(item.uploadId));
          } else if (item.uploadId) {
            Object.assign(entry, { phase: 'queued', message: null, uploadId: item.uploadId, batchId: registered.batchId });
          } else {
            this.reject(entry, item.error?.code ?? null, 400);
          }
        }
        return;
      } catch (error) {
        if (this.noResponse(error)) return;
        const problem = toApiError(error as HttpErrorResponse);
        if (problem.status === 429) {
          // No room for more registered uploads: the files say why they are waiting.
          if (problem.code === 'too_many_registered_uploads') {
            pending.forEach((e) => (e.message = uploadMessage(problem.code ?? null, 429)));
            this.changed();
          }
          await delay((problem.retryAfterSeconds ?? BUSY_SECONDS) * 1000);
        } else if (problem.status === 503 && attempt < REGISTER_ATTEMPTS) {
          await delay((problem.retryAfterSeconds ?? 2 ** attempt++) * 1000);
        } else {
          this.rejectBatch(pending, problem);
          return;
        }
      }
    }
  }

  private rejectBatch(batch: Entry[], problem: ApiError): void {
    const retriable = problem.status === 0 || problem.status === 429 || problem.status >= 500;
    for (const entry of batch.filter((e) => this.has(e))) {
      if (problem.code === 'quota_exceeded') {
        Object.assign(entry, { phase: 'failed', message: quotaMessage(problem.quota), retry: 'register' });
      } else {
        this.reject(entry, problem.code ?? null, problem.status);
        if (retriable) entry.retry = 'register';
      }
    }
    this.changed();
  }

  private reject(entry: Entry, code: string | null, status: number): void {
    const conflict = code === 'name_conflict';
    entry.phase = conflict ? 'conflict' : 'failed';
    entry.message = uploadMessage(code, status);
    entry.retry = conflict || code === 'quota_exceeded' || code === 'storage_busy' ? 'register' : null;
  }

  private async transfer(entry: Entry): Promise<void> {
    if (!entry.transfer) {
      const uploader = await this.loadUploader().catch(() => null);
      // The chunk with the client could not be loaded.
      if (!uploader) return this.failed(entry, { status: 0, code: null, resumable: true });
      // Paused, cancelled or offline while the client was loading.
      if (!this.has(entry) || entry.phase !== 'uploading' || entry.transfer) return this.startIfWanted(entry);
      entry.transfer = uploader.create({
        uploadId: entry.uploadId!,
        file: entry.file,
        mtime: new Date(entry.file.lastModified).toISOString(),
        chunkSize: this.chunkSize,
        accessToken: () => this.auth.getValidAccessToken(),
        refresh: () => this.auth.refresh(),
        signedIn: () => this.auth.user() !== null,
        progress: (sent) => this.progress(entry, sent),
        done: () => void this.finish(entry),
        failed: (failure) => this.failed(entry, failure),
        unreachable: () => this.connectivity.reportNoResponse(),
      });
    }
    this.startIfWanted(entry);
  }

  private startIfWanted(entry: Entry): void {
    if (this.has(entry) && entry.phase === 'uploading') entry.transfer?.start();
  }

  private progress(entry: Entry, sent: number): void {
    const now = Date.now();
    this.sentTotal += Math.max(0, sent - entry.sent);
    this.samples = [...this.samples.filter((s) => now - s.at < SPEED_WINDOW_MS), { at: now, bytes: this.sentTotal }];
    entry.sent = sent;
    this.version.update((v) => v + 1);
  }

  private speed(): number | null {
    const first = this.samples[0];
    const last = this.samples.at(-1);
    if (!first || !last || last.at === first.at) return null;
    if (!this.entries.some((e) => e.phase === 'uploading')) return null;
    return Math.round(((last.bytes - first.bytes) * 1000) / (last.at - first.at));
  }

  private failed(entry: Entry, failure: TransferFailure): void {
    if (!this.has(entry)) return;
    // Resumable with a 401: the token could not be renewed, but the Session is still there.
    this.reject(entry, failure.code, failure.resumable && failure.status === 401 ? 0 : failure.status);
    if (failure.unreadable) entry.message = unreadableFile();
    if (failure.resumable) entry.retry = 'transfer';
    this.changed();
  }

  /** Every byte is on the server: asks for the result, and for the finalization again when it failed for now. */
  private async finish(entry: Entry): Promise<void> {
    Object.assign(entry, { phase: 'finishing', sent: entry.file.size, paused: false });
    this.changed();
    let asked = false;
    for (let attempt = 0; attempt < STATUS_ATTEMPTS && this.has(entry); ) {
      try {
        const status: UploadStatus = await firstValueFrom(this.api.status(entry.uploadId!));
        if (status.result) return this.succeed(entry, status.finalName);
        if (status.error && !status.error.retryable) return this.failed(entry, { status: 409, code: status.error.code, resumable: false });
        if (status.state !== 'finalizing' && !asked) {
          const finalized = await firstValueFrom(this.api.finalize(entry.uploadId!));
          asked = true;
          // The name it was saved under is only in the state: read it at once.
          if (finalized.result) continue;
        }
        await delay(Math.min(30_000, 1000 * 2 ** attempt++));
      } catch (error) {
        if (this.noResponse(error)) {
          entry.unsaved = true;
          return this.changed();
        }
        const problem = toApiError(error as HttpErrorResponse);
        if (problem.status !== 429) return this.unfinished(entry, problem.code ?? null, problem.status);
        await delay((problem.retryAfterSeconds ?? BUSY_SECONDS) * 1000);
      }
    }
    this.unfinished(entry, null, 503);
  }

  private unfinished(entry: Entry, code: string | null, status: number): void {
    if (!this.has(entry)) return;
    this.reject(entry, code, status);
    if (status === 0 || status === 429 || status >= 500) entry.retry = 'finalize';
    this.changed();
  }

  /** True when the server did not answer, which the connectivity is told so that it asks until it does. */
  private noResponse(error: unknown): boolean {
    const { status, error: body } = error as HttpErrorResponse;
    if (!isNoResponse(status, body)) return false;
    this.connectivity.reportNoResponse();
    return true;
  }

  private succeed(entry: Entry, finalName: string | undefined): void {
    if (!this.has(entry)) return;
    Object.assign(entry, { phase: 'done', message: null, finalName: finalName && finalName !== entry.name.split('/').at(-1) ? finalName : null });
    this.changed();
    this.completed.next(entry.parentId);
  }

  /** Sends a cancellation without waiting for it; a rate limited one is sent again. */
  private ignore(request: Observable<unknown>): void {
    const again = (error: HttpErrorResponse) => {
      const problem = toApiError(error);
      return problem.status === 429 ? timer((problem.retryAfterSeconds ?? BUSY_SECONDS) * 1000) : throwError(() => error);
    };
    request.pipe(retry({ delay: again })).subscribe({ error: () => {} });
  }
}

function displayState(entry: Entry, online: boolean): UploadDisplayState {
  if (!ACTIVE.includes(entry.phase) || entry.phase === 'finishing') return entry.phase;
  if (entry.paused) return 'paused';
  return online ? entry.phase : 'offline';
}

/** 1 to 255 characters, no `/`, no control characters, not `.` nor `..`. */
function isValidName(name: string): boolean {
  const length = [...name].length;
  return length > 0 && length <= 255 && name !== '.' && name !== '..' && !/[/\u0000-\u001f\u007f-\u009f]/.test(name);
}

const sum = (values: number[]): number => values.reduce((a, b) => a + b, 0);
const delay = (ms: number): Promise<void> => new Promise((resolve) => setTimeout(resolve, ms));
