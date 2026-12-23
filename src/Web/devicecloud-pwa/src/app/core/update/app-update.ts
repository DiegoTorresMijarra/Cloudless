import { Injectable, inject, signal } from '@angular/core';
import { SwUpdate } from '@angular/service-worker';
import { BROWSER_LOCATION } from '../browser';

/** A new version of the PWA downloaded by the service worker (pwa.md section 10.1). It never reloads on its own. */
@Injectable({ providedIn: 'root' })
export class AppUpdate {
  private readonly location = inject(BROWSER_LOCATION);
  private readonly ready = signal(false);
  readonly available = this.ready.asReadonly();

  constructor() {
    const updates = inject(SwUpdate, { optional: true });
    if (updates?.isEnabled) {
      updates.versionUpdates.subscribe((event) => {
        if (event.type === 'VERSION_READY') this.ready.set(true);
      });
    }
  }

  reload(): void {
    this.location.reload();
  }
}
