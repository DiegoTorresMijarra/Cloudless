import { Dialog } from '@angular/cdk/dialog';
import { DestroyRef, inject } from '@angular/core';
import { AuthService } from '../../core/auth/auth.service';

/**
 * A dialog shows what belongs to one person: when the Session ends, or another one takes the tab, they all close,
 * `disableClose` included, and whoever awaits one gets a cancel. For the constructor of the frame that has a Session,
 * so that the first load does not carry the dialogs of the CDK.
 */
export function closeDialogsOnSignOut(): void {
  const dialog = inject(Dialog);
  const unregister = inject(AuthService).onPersonGone(() => dialog.closeAll());
  inject(DestroyRef).onDestroy(unregister);
}
