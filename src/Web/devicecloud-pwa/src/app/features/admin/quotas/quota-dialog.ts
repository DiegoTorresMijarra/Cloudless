import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder } from '@angular/forms';
import { Observable, firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { SizeUnit, quotaFieldValue, readQuota } from '../../../shared/ui/byte-size';
import { FormError } from '../../../shared/ui/form-error';
import { QuotaField } from '../../../shared/ui/quota-field';

export interface QuotaDialogData {
  readonly title: string;
  readonly hint: string;
  readonly quotaBytes: number | null;
  readonly save: (quotaBytes: number | null) => Observable<void>;
}

/** Edits the quota of a Space or a user. Closes with `true` once the server has it. */
@Component({
  selector: 'app-quota-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormError, QuotaField],
  template: `
    <div class="dc-dialog max-h-[90vh] overflow-y-auto">
      <h2 id="quota-dialog-title" class="break-words">{{ data.title }}</h2>
      <form class="mt-4 flex flex-wrap items-end gap-4" (submit)="send($event)" novalidate>
        <app-quota-field prefix="edit" [quota]="form.controls.quota" [unit]="form.controls.unit" />
        <p class="dc-hint w-full" id="edit-quota-hint">{{ data.hint }}</p>
        <div class="w-full empty:hidden"><app-form-error [message]="error()" /></div>
        <div class="flex w-full flex-wrap justify-end gap-3">
          <button i18n type="button" class="dc-button dc-button-secondary" [attr.aria-disabled]="busy()" (click)="dismiss()">Cancelar</button>
          <button i18n type="submit" class="dc-button dc-button-primary" [attr.aria-disabled]="busy()">Guardar la cuota</button>
        </div>
      </form>
    </div>
  `,
})
export class QuotaDialog {
  protected readonly data = inject<QuotaDialogData>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<boolean>>(DialogRef);
  private readonly initial = quotaFieldValue(this.data.quotaBytes);
  protected readonly form = inject(NonNullableFormBuilder).group({ quota: this.initial.value, unit: this.initial.unit as SizeUnit });
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);

  protected dismiss(): void {
    if (!this.busy()) this.ref.close(false);
  }

  protected async send(event: Event): Promise<void> {
    event.preventDefault();
    if (this.busy()) return;
    const { quota, unit } = this.form.getRawValue();
    const bytes = readQuota(quota, unit, this.data.quotaBytes);
    if (bytes === undefined) {
      this.error.set({ text: $localize`La cuota no es válida: escribe un número o déjala vacía`, details: [] });
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    // Closing while it saves would leave the list showing the old quota.
    this.ref.disableClose = true;
    try {
      await firstValueFrom(this.data.save(bytes), { defaultValue: undefined });
      this.ref.close(true);
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
      this.ref.disableClose = false;
      this.busy.set(false);
    }
  }
}
