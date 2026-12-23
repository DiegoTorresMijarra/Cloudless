import { Injectable, signal } from '@angular/core';

/** What the security notice of the shell and «Mi cuenta» share (issue 0172): features and layout do not import each other. */
@Injectable({ providedIn: 'root' })
export class SecurityNoticeState {
  /** Grows with each notice marked as read, so that «Actividad de seguridad» loads again. */
  readonly acknowledged = signal(0);
  /** The user chose «Cambiar la contraseña» in the notice: `/account` focuses that form and clears the flag. */
  readonly passwordRequested = signal(false);
}
