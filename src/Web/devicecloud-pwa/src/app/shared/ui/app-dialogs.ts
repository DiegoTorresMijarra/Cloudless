import { Observable } from 'rxjs';
import { ApiError } from '../../core/http/api-error';
import { Dialog, DialogRef, DIALOG_DATA } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';

/**
 * A one-time secret: an invitation or password reset link, or the secret of a Token (issue 0037). It lives only in the
 * open dialog: never in a store, a URL, storage or a log.
 */
export interface OneTimeLinkData {
  readonly title: string;
  readonly label: string;
  /** The link or the secret shown once. */
  readonly url: string;
  readonly expiresAt: string;
  /** Replaces the default notice about sending the link to the person. */
  readonly notice?: string;
  /** Text of the copy button (default «Copiar el enlace») and of its confirmation (default «Enlace copiado»). */
  readonly copyLabel?: string;
  readonly copiedText?: string;
}

export interface ConfirmData {
  readonly title: string;
  readonly message: string;
  readonly confirmLabel: string;
}

const expiryFormat = new Intl.DateTimeFormat('es-ES', { dateStyle: 'long', timeStyle: 'short' });

@Component({
  selector: 'app-one-time-link-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="dc-dialog">
      <h2 id="one-time-link-title">{{ data.title }}</h2>
      <p class="mt-2" data-testid="one-time-link-notice">
        {{ data.notice ?? 'Copia el enlace y envíaselo a la persona por un canal de confianza. No se volverá a mostrar.' }}
      </p>
      <div class="dc-field mt-4">
        <label class="dc-label" for="one-time-link">{{ data.label }}</label>
        <input class="dc-input font-mono text-sm" id="one-time-link" type="text" readonly [value]="data.url" (focus)="select($event)" />
      </div>
      <p class="dc-hint mt-2" data-testid="one-time-link-expiry">Caduca el {{ expiry }}.</p>
      <div class="min-h-6 mt-2" role="status">{{ copyStatus() }}</div>
      <div class="mt-4 flex flex-wrap justify-end gap-3">
        <button type="button" class="dc-button dc-button-secondary" (click)="copy()">{{ data.copyLabel ?? 'Copiar el enlace' }}</button>
        <button type="button" class="dc-button dc-button-primary" (click)="close()">Cerrar</button>
      </div>
    </div>
  `,
})
export class OneTimeLinkDialog {
  protected readonly data = inject<OneTimeLinkData>(DIALOG_DATA);
  private readonly ref = inject(DialogRef);
  protected readonly expiry = expiryFormat.format(new Date(this.data.expiresAt));
  protected readonly copyStatus = signal('');

  protected async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.data.url);
      this.copyStatus.set(this.data.copiedText ?? 'Enlace copiado');
    } catch {
      this.copyStatus.set('No se ha podido copiar. Selecciona el texto y cópialo a mano.');
    }
  }

  protected select(event: Event): void {
    (event.target as HTMLInputElement).select();
  }

  protected close(): void {
    this.ref.close();
  }
}

@Component({
  selector: 'app-confirm-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="dc-dialog">
      <h2 id="confirm-dialog-title">{{ data.title }}</h2>
      <p class="mt-2" id="confirm-dialog-message">{{ data.message }}</p>
      <div class="mt-6 flex flex-wrap justify-end gap-3">
        <button type="button" class="dc-button dc-button-secondary" (click)="answer(false)">Cancelar</button>
        <button type="button" class="dc-button dc-button-primary" (click)="answer(true)">{{ data.confirmLabel }}</button>
      </div>
    </div>
  `,
})
export class ConfirmDialog {
  protected readonly data = inject<ConfirmData>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<boolean>>(DialogRef);

  protected answer(confirmed: boolean): void {
    this.ref.close(confirmed);
  }
}

/** Modal dialogs of the pages (user administration, Devices, Tokens), over the Angular CDK (ADR-0027). A service so the pages can be tested without overlays. */
@Injectable({ providedIn: 'root' })
export class AppDialogs {
  private readonly dialog = inject(Dialog);

  async showOneTimeLink(data: OneTimeLinkData): Promise<void> {
    const ref = this.dialog.open(OneTimeLinkDialog, {
      data,
      ariaLabelledBy: 'one-time-link-title',
      // The link is lost on close: do not close it by a stray click outside.
      disableClose: true,
      autoFocus: '#one-time-link',
      restoreFocus: true,
    });
    await firstValueFrom(ref.closed);
  }

  async confirm(data: ConfirmData): Promise<boolean> {
    const ref = this.dialog.open<boolean>(ConfirmDialog, {
      data,
      role: 'alertdialog',
      ariaLabelledBy: 'confirm-dialog-title',
      ariaDescribedBy: 'confirm-dialog-message',
      autoFocus: 'first-tabbable',
      restoreFocus: true,
    });
    return (await firstValueFrom(ref.closed)) === true;
  }

  async sendWithConfirmation<T>(
    send: (confirm: boolean) => Observable<T>,
    describe: (error: ApiError) => ConfirmData,
  ): Promise<T | null> {
    return null;
  }
}
