import { Injectable } from '@angular/core';

/** Shows the unread password reset notices of whoever uses the shell (issue 0172, Q62). */
@Injectable({ providedIn: 'root' })
export class SecurityNotices {
  /** `userId` of the signed in user, or null when the shell goes away. */
  watch(userId: string | null): void {
    void userId;
  }
}
