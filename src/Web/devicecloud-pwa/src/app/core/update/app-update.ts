import { Injectable, signal } from '@angular/core';

@Injectable({ providedIn: 'root' })
export class AppUpdate {
  readonly available = signal(false).asReadonly();
  reload(): void {}
}
