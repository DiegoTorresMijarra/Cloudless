import { Injectable, InjectionToken, signal } from '@angular/core';

/** Time between two checks of the server while it does not answer, in milliseconds. */
export const CONNECTIVITY_PROBE_MS = new InjectionToken<number>('CONNECTIVITY_PROBE_MS', { providedIn: 'root', factory: () => 5000 });

/** Whether the server can be reached (pwa.md section 10.1). */
@Injectable({ providedIn: 'root' })
export class ConnectivityService {
  readonly online = signal(true).asReadonly();

  reportResponse(): void {}

  reportNoResponse(): void {}
}
