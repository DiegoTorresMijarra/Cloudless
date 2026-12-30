import { DOCUMENT } from '@angular/common';
import { Injectable, inject, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { ApprovalsApi } from '../../shared/api/approvals-api';

const PERIOD_MS = 60_000;

/**
 * The number next to «Aprobaciones» (issue 0292): asked on entry, on coming back to the tab and every 60 s while it
 * is visible. Never two requests at once, and a failure is silent. The unseen rejections of the superadmin
 * are counted apart (issue 0306).
 */
@Injectable({ providedIn: 'root' })
export class ApprovalCounter {
  private readonly api = inject(ApprovalsApi);
  private readonly document = inject(DOCUMENT);
  private readonly count = signal(0);
  readonly pending = this.count.asReadonly();
  private readonly rejections = signal(0);
  /** Own requests the superadmin rejected and the owner has not opened yet. */
  readonly rejectedBySuperadmin = this.rejections.asReadonly();

  private userId: string | null = null;
  private request: Subscription | null = null;
  private timer: ReturnType<typeof setInterval> | null = null;
  private again = false;
  private readonly onVisibility = () => this.schedule(true);

  /** Who to count for; null stops. */
  watch(userId: string | null): void {
    if (userId === this.userId) return;
    this.userId = userId;
    this.count.set(0);
    this.rejections.set(0);
    this.request?.unsubscribe();
    this.request = null;
    this.again = false;
    this.document.removeEventListener('visibilitychange', this.onVisibility);
    if (userId !== null) this.document.addEventListener('visibilitychange', this.onVisibility);
    this.schedule(true);
  }

  /** After a decision: the number asked before it no longer counts. */
  refresh(): void {
    if (this.userId === null) return;
    if (this.request) this.again = true;
    else this.ask();
  }

  private schedule(askNow: boolean): void {
    if (this.timer !== null) clearInterval(this.timer);
    this.timer = null;
    if (this.userId === null || this.document.visibilityState !== 'visible') return;
    this.timer = setInterval(() => this.tick(), PERIOD_MS);
    if (askNow) this.tick();
  }

  private tick(): void {
    if (!this.request) this.ask();
  }

  private ask(): void {
    let done = false;
    const finish = () => {
      done = true;
      this.request = null;
      if (this.again) {
        this.again = false;
        this.ask();
      }
    };
    const request = this.api.summary().subscribe({
      next: ({ pending, rejectedBySuperadmin }) => {
        this.count.set(pending);
        this.rejections.set(rejectedBySuperadmin);
        finish();
      },
      error: finish,
    });
    if (!done) this.request = request;
  }
}
