import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { SIZE_UNITS, SizeUnit } from './byte-size';

/**
 * Size and unit of a quota, as two fields of the surrounding form. The parent gives the hint, with the id
 * `<prefix>-quota-hint`; `readQuota` turns the two values into bytes.
 */
@Component({
  selector: 'app-quota-field',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule],
  host: { class: 'contents' },
  template: `
    <div class="dc-field">
      <label i18n class="dc-label" [for]="prefix() + '-quota'">Cuota</label>
      <input
        class="dc-input w-32"
        type="text"
        inputmode="decimal"
        autocomplete="off"
        [id]="prefix() + '-quota'"
        [formControl]="quota()"
        [attr.aria-describedby]="prefix() + '-quota-hint'"
      />
    </div>
    <div class="dc-field">
      <label i18n class="dc-label" [for]="prefix() + '-quota-unit'">Unidad de la cuota</label>
      <select class="dc-input" [id]="prefix() + '-quota-unit'" [formControl]="unit()">
        @for (option of units; track option) {
          <option [value]="option">{{ option }}</option>
        }
      </select>
    </div>
  `,
})
export class QuotaField {
  readonly prefix = input.required<string>();
  readonly quota = input.required<FormControl<string>>();
  readonly unit = input.required<FormControl<SizeUnit>>();

  protected readonly units = SIZE_UNITS;
}
