import { ChangeDetectionStrategy, Component, ElementRef, input, output, viewChild } from '@angular/core';
import { Unit } from './setting-values';

/** A number with its unit (size or duration): the text is kept as written, with decimal comma. */
@Component({
  selector: 'app-unit-field',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="flex flex-wrap items-end gap-2">
      <div class="dc-field grow">
        <label class="dc-label" [for]="controlId()">{{ label() }}</label>
        <input
          #number
          class="dc-input"
          type="text"
          inputmode="decimal"
          autocomplete="off"
          [id]="controlId()"
          [value]="text()"
          [disabled]="disabled()"
          [attr.aria-invalid]="invalid() ? 'true' : null"
          [attr.aria-describedby]="describedBy()"
          (input)="textChange.emit(number.value)"
        />
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" [for]="controlId() + '-unit'">Unidad</label>
        <select #select class="dc-input" [id]="controlId() + '-unit'" [disabled]="disabled()" (change)="unitChange.emit(select.value)">
          @for (option of units(); track option.id) {
            <option [value]="option.id" [selected]="option.id === unit()">{{ option.label }}</option>
          }
        </select>
      </div>
    </div>
  `,
})
export class UnitField {
  readonly controlId = input.required<string>();
  readonly label = input.required<string>();
  readonly text = input.required<string>();
  readonly unit = input.required<string>();
  readonly units = input.required<readonly Unit[]>();
  readonly disabled = input(false);
  readonly invalid = input(false);
  readonly describedBy = input<string | null>(null);
  readonly textChange = output<string>();
  readonly unitChange = output<string>();

  private readonly number = viewChild.required<ElementRef<HTMLInputElement>>('number');

  focus(): void {
    this.number().nativeElement.focus();
  }
}
