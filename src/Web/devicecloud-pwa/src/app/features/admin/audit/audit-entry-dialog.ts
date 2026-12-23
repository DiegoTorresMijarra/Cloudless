import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Button } from '../../../shared/ui/button';

export interface AuditEntryView {
  readonly fields: readonly (readonly [string, string])[];
  readonly details: readonly (readonly [string, string])[];
}

/** One entry of the audit log: its data and `details` as key and value, always as text. */
@Component({
  selector: 'app-audit-entry-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <div class="dc-dialog max-h-[90vh] overflow-y-auto">
      <div class="flex flex-wrap items-center justify-between gap-4">
        <h2 i18n id="audit-entry-title">Entrada de auditoría</h2>
        <button i18n dcButton variant="secondary" type="button" (click)="ref.close()">Cerrar</button>
      </div>
      <dl class="mt-4 flex flex-col gap-2">
        @for (field of data.fields; track field[0]) {
          <div>
            <dt class="dc-hint">{{ field[0] }}</dt>
            <dd class="break-all">{{ field[1] }}</dd>
          </div>
        }
      </dl>
      <h3 i18n class="mt-4 font-medium">Detalles</h3>
      @if (data.details.length === 0) {
        <p i18n>Sin detalles.</p>
      } @else {
        <dl class="mt-2 flex flex-col gap-2">
          @for (pair of data.details; track $index) {
            <div>
              <dt class="dc-hint break-all">{{ pair[0] }}</dt>
              <dd class="break-all whitespace-pre-wrap">{{ pair[1] }}</dd>
            </div>
          }
        </dl>
      }
    </div>
  `,
})
export class AuditEntryDialog {
  protected readonly data = inject<AuditEntryView>(DIALOG_DATA);
  protected readonly ref = inject(DialogRef);
}
