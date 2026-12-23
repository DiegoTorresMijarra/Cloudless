import { Injectable, Injector, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { SecurityNoticeState } from '../core/security/security-notice-state';
import { IdentityApi, SecurityNotice } from '../shared/api/identity-api';

/** Shows the unread password reset notices of whoever uses the shell (issue 0172, Q62). */
@Injectable({ providedIn: 'root' })
export class SecurityNotices {
  private readonly api = inject(IdentityApi);
  private readonly state = inject(SecurityNoticeState);
  private readonly injector = inject(Injector);

  private userId: string | null = null;
  /** Grows with each change of user: answers for the previous one are dropped. */
  private generation = 0;
  private ref: { close(): void } | null = null;

  /** `userId` of the signed in user, or null when the shell goes away. */
  watch(userId: string | null): void {
    if (userId === this.userId) return;
    this.userId = userId;
    const generation = ++this.generation;
    this.ref?.close();
    this.ref = null;
    this.state.passwordRequested.set(false);
    if (userId !== null) void this.show(generation);
  }

  private async show(generation: number): Promise<void> {
    let notices: SecurityNotice[];
    let dialog: typeof import('./security-notice-dialog');
    try {
      notices = await firstValueFrom(this.api.securityNotices());
      if (generation !== this.generation || notices.length === 0) return;
      dialog = await import('./security-notice-dialog');
    } catch {
      // The notice never gets in the way of entering: it is asked again on the next login or reload.
      return;
    }
    if (generation !== this.generation) return;
    const ref = dialog.openSecurityNotices(this.injector, notices);
    this.ref = ref;
    const result = await firstValueFrom(ref.closed);
    if (result === 'password') this.state.passwordRequested.set(true);
    else if (result === 'read') document.getElementById('main')?.focus();
  }
}
