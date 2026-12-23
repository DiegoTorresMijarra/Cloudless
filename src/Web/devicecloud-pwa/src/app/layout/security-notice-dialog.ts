import { Dialog, DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, afterNextRender, computed, inject, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { SecurityNoticeState } from '../core/security/security-notice-state';
import { toApiError } from '../core/http/api-error';
import { UserMessage } from '../core/http/error-messages';
import { IdentityApi, SecurityNotice } from '../shared/api/identity-api';
import { Button } from '../shared/ui/button';
import { FormError } from '../shared/ui/form-error';
import { formatDateTime } from '../shared/ui/format';

/** `read`: every notice is marked; `password`: the user goes to change it, nothing else is marked. */
export type SecurityNoticeResult = 'read' | 'password';

/** Opens the unread notices, one at a time. Only «Entendido» and the link close it: neither Escape nor the backdrop. */
export function openSecurityNotices(
  injector: Injector,
  notices: readonly SecurityNotice[],
): DialogRef<SecurityNoticeResult, SecurityNoticeDialog> {
  return injector.get(Dialog).open<SecurityNoticeResult, readonly SecurityNotice[], SecurityNoticeDialog>(SecurityNoticeDialog, {
    data: notices,
    role: 'alertdialog',
    disableClose: true,
    closeOnNavigation: false,
    ariaLabelledBy: 'security-notice-title',
    ariaDescribedBy: 'security-notice-text',
    autoFocus: '#security-notice-text',
    restoreFocus: false,
  });
}

@Component({
  selector: 'app-security-notice-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Button, FormError],
  template: `
    <div class="dc-dialog max-h-[90vh] overflow-y-auto">
      <h2 i18n id="security-notice-title">Aviso de seguridad</h2>
      @if (notices.length > 1) {
        <p i18n class="dc-hint">Aviso {{ position() }} de {{ notices.length }}</p>
      }
      <p #text class="mt-4" id="security-notice-text" tabindex="-1">{{ message() }}</p>
      <app-form-error [message]="error()" />
      <div class="mt-6 flex flex-wrap items-center justify-between gap-3">
        <a i18n class="dc-touch" routerLink="/account" (click)="changePassword()">Cambiar la contraseña</a>
        <button i18n dcButton type="button" [attr.aria-disabled]="saving()" (click)="acknowledge()">Entendido</button>
      </div>
    </div>
  `,
})
export class SecurityNoticeDialog {
  protected readonly notices = inject<readonly SecurityNotice[]>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<SecurityNoticeResult>>(DialogRef);
  private readonly api = inject(IdentityApi);
  private readonly state = inject(SecurityNoticeState);
  private readonly injector = inject(Injector);
  private readonly text = viewChild.required<ElementRef<HTMLElement>>('text');
  private destroyed = false;

  private readonly index = signal(0);
  protected readonly position = computed(() => this.index() + 1);
  protected readonly saving = signal(false);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly message = computed(() => describe(this.notices[this.index()]));

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.destroyed = true));
  }

  protected changePassword(): void {
    this.ref.close('password');
  }

  protected async acknowledge(): Promise<void> {
    if (this.saving()) return;
    this.saving.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(this.api.acknowledgeSecurityNotice(this.notices[this.index()].id), { defaultValue: undefined });
    } catch (failure) {
      // A notice that no longer exists cannot be marked: keeping the dialog would trap the user.
      if (toApiError(failure).code !== 'notice_not_found') {
        this.error.set({ text: $localize`No se pudo guardar; inténtalo otra vez`, details: [] });
        this.saving.set(false);
        return;
      }
    }
    this.state.acknowledged.update((count) => count + 1);
    if (this.destroyed) return;
    this.saving.set(false);
    if (this.position() === this.notices.length) {
      this.ref.close('read');
      return;
    }
    this.index.update((index) => index + 1);
    afterNextRender(() => this.text().nativeElement.focus(), { injector: this.injector });
  }
}

function describe({ issuedBy, issuedAt }: SecurityNotice): string {
  const date = formatDateTime(issuedAt);
  return issuedBy
    ? $localize`Tu contraseña la restableció ${issuedBy.displayName}:name: (${issuedBy.userName}:userName:) el ${date}:date:. Si no lo pediste, cámbiala y avisa al superadmin.`
    : $localize`Tu contraseña se restableció desde el servidor el ${date}:date:. Si no lo pediste, cámbiala y avisa al superadmin.`;
}
