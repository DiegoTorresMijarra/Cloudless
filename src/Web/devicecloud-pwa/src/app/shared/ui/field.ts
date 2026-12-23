import { ChangeDetectionStrategy, Component, Directive, inject, input } from '@angular/core';

let nextField = 0;

/**
 * Form field: label, hint and error tied to the projected control, which carries `dcControl`.
 * `<dc-field label="…" [error]="error()"><input dcControl class="dc-input" /></dc-field>`
 */
@Component({
  selector: 'dc-field',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'dc-field' },
  template: `
    <label class="dc-label" [for]="controlId">{{ label() }}</label>
    <ng-content />
    @if (hint()) {
      <p class="dc-hint" [id]="hintId">{{ hint() }}</p>
    }
    @if (error()) {
      <p class="dc-field-error" role="alert" [id]="errorId">{{ error() }}</p>
    }
  `,
})
export class Field {
  readonly label = input.required<string>();
  readonly hint = input<string | null>(null);
  readonly error = input<string | null>(null);

  private readonly number = nextField++;
  readonly controlId = `dc-field-${this.number}`;
  readonly hintId = `${this.controlId}-hint`;
  readonly errorId = `${this.controlId}-error`;

  describedBy(): string | null {
    return [this.hint() ? this.hintId : null, this.error() ? this.errorId : null].filter(Boolean).join(' ') || null;
  }
}

@Directive({
  selector: '[dcControl]',
  host: {
    '[id]': 'field.controlId',
    '[attr.aria-describedby]': 'field.describedBy()',
    '[attr.aria-invalid]': "field.error() ? 'true' : null",
  },
})
export class FieldControl {
  protected readonly field = inject(Field);
}
