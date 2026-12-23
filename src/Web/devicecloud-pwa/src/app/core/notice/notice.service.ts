import { LiveAnnouncer } from '@angular/cdk/a11y';
import { Injectable, inject, signal } from '@angular/core';

/** One-off notice shown by the shell in a live region (for example «No tienes permiso para ver esta página»). */
@Injectable({ providedIn: 'root' })
export class NoticeService {
  private readonly current = signal<string | null>(null);
  readonly message = this.current.asReadonly();

  private readonly announcer = inject(LiveAnnouncer);

  /** Shows and announces it; `assertive` is for errors. */
  show(text: string, politeness: 'polite' | 'assertive' = 'polite'): void {
    void this.announcer.announce(text, politeness);
    this.current.set(text);
  }

  dismiss(): void {
    this.current.set(null);
  }
}
