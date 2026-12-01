import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { IdentityApi } from '../../shared/api/identity-api';

/** Whether the first start is still pending (`GET /api/setup/status`). Once completed it never comes back. */
@Injectable({ providedIn: 'root' })
export class SetupStatusService {
  private readonly api = inject(IdentityApi);
  private completed = false;
  private pending: Promise<boolean> | null = null;

  /** True only while the server reports `setupRequired`; false if it cannot be asked (the login reports the error). */
  setupRequired(): Promise<boolean> {
    if (this.completed) return Promise.resolve(false);
    this.pending ??= firstValueFrom(this.api.setupStatus())
      .then((status) => {
        if (!status.setupRequired) this.completed = true;
        return status.setupRequired;
      })
      .catch(() => false)
      .finally(() => (this.pending = null));
    return this.pending;
  }

  markCompleted(): void {
    this.completed = true;
  }
}
