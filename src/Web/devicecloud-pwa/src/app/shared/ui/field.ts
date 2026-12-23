import { Component, Directive, input } from '@angular/core';

@Directive({ selector: '[dcControl]' })
export class FieldControl {}

@Component({ selector: 'dc-field', template: '<ng-content />' })
export class Field {
  readonly label = input.required<string>();
  readonly hint = input<string | null>(null);
  readonly error = input<string | null>(null);
}
