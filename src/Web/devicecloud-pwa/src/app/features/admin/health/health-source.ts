import { signal } from '@angular/core';
import { Observable, firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';

/** One of the three queries of the panel. Its data survives a failed reload, with the time it was taken. */
export class HealthSource<T> {
  readonly data = signal<T | null>(null);
  readonly loadedAt = signal<string | null>(null);
  readonly error = signal<UserMessage | null>(null);
  readonly loading = signal(false);

  private pending: Promise<boolean> | null = null;

  constructor(private readonly request: () => Observable<T>) {}

  /** Never overlaps: while a request is in flight, its result is the one returned. */
  load(): Promise<boolean> {
    return (this.pending ??= this.fetch().finally(() => (this.pending = null)));
  }

  private async fetch(): Promise<boolean> {
    this.loading.set(true);
    try {
      this.data.set(await firstValueFrom(this.request()));
      this.loadedAt.set(new Date().toISOString());
      this.error.set(null);
      return true;
    } catch (failure) {
      this.error.set(describeError(toApiError(failure)));
      return false;
    } finally {
      this.loading.set(false);
    }
  }
}
