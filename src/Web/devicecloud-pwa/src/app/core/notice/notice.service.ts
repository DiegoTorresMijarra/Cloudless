import { Injectable, signal } from '@angular/core';

/** One-off notice shown by the shell in a live region (for example «No tienes permiso para ver esta página»). */
@Injectable({ providedIn: 'root' })
export class NoticeService {
  private readonly current = signal<string | null>(null);
  readonly message = this.current.asReadonly();

  show(text: string): void {
    this.current.set(text);
  }

  dismiss(): void {
    this.current.set(null);
  }
}
