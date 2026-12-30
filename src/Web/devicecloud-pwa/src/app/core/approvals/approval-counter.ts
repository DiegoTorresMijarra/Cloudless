import { Injectable, signal } from '@angular/core';

@Injectable({ providedIn: 'root' })
export class ApprovalCounter {
  readonly pending = signal(0).asReadonly();
  watch(_userId: string | null): void {}
  refresh(): void {}
}
