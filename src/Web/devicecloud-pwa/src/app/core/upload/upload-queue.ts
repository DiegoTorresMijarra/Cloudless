import { Injectable, computed, signal } from '@angular/core';
import { Subject } from 'rxjs';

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
  readonly totalBytes: number;
  readonly sentBytes: number;
  readonly bytesPerSecond: number | null;
  readonly secondsLeft: number | null;
}

/** The upload queue of the tab: it outlives the pages that add files to it (pwa.md section 5.2). */
@Injectable({ providedIn: 'root' })
export class UploadQueue {
  private readonly list = signal<readonly UploadItem[]>([]);
  readonly items = this.list.asReadonly();
  readonly summary = computed<UploadSummary>(() => ({
    total: 0,
    done: 0,
    failed: 0,
    cancelled: 0,
    totalBytes: 0,
    sentBytes: 0,
    bytesPerSecond: null,
    secondsLeft: null,
  }));
  /** Folder that received a new Version. */
  readonly completed = new Subject<string>();

  add(_parentId: string, _files: readonly File[]): void {}
  pause(_key: string): void {}
  resume(_key: string): void {}
  cancel(_key: string): void {}
  retry(_key: string): void {}
  pauseAll(): void {}
  resumeAll(): void {}
  cancelAll(): void {}
  clearFinished(): void {}
}
