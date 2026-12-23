import { DestroyRef, Injectable, InjectionToken, computed, inject, signal } from '@angular/core';
import { IdentityApi } from '../../shared/api/identity-api';

/** Time between two checks of the server while it does not answer, in milliseconds. */
export const CONNECTIVITY_PROBE_MS = new InjectionToken<number>('CONNECTIVITY_PROBE_MS', { providedIn: 'root', factory: () => 5000 });

/**
 * Whether the server can be reached (pwa.md section 10.1): the browser has a network and the last request got an
 * answer. connectivityInterceptor feeds it; while the server is silent it is asked again every few seconds, so the
 * state recovers even if every action that needs the network is disabled.
 */
@Injectable({ providedIn: 'root' })
export class ConnectivityService {
  private readonly api = inject(IdentityApi);
  private readonly probeMs = inject(CONNECTIVITY_PROBE_MS);
  private readonly network = signal(navigator.onLine);
  private readonly answering = signal(true);
  private probe: ReturnType<typeof setTimeout> | undefined;

  readonly online = computed(() => this.network() && this.answering());

  constructor() {
    const up = () => {
      this.network.set(true);
      this.reportResponse();
    };
    const down = () => {
      this.network.set(false);
      this.stopProbing();
    };
    window.addEventListener('online', up);
    window.addEventListener('offline', down);
    inject(DestroyRef).onDestroy(() => {
      window.removeEventListener('online', up);
      window.removeEventListener('offline', down);
      this.stopProbing();
    });
  }

  reportResponse(): void {
    this.stopProbing();
    this.answering.set(true);
  }

  reportNoResponse(): void {
    this.answering.set(false);
    this.scheduleProbe();
  }

  private scheduleProbe(): void {
    if (this.probe !== undefined || !this.network()) return;
    this.probe = setTimeout(() => {
      this.probe = undefined;
      // The interceptor reports the outcome; another failure schedules the next check.
      this.api.setupStatus().subscribe({ error: () => undefined });
    }, this.probeMs);
  }

  private stopProbing(): void {
    clearTimeout(this.probe);
    this.probe = undefined;
  }
}
