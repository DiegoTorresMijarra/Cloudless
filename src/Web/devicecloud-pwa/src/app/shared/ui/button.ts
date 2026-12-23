import { Directive, input } from '@angular/core';

@Directive({ selector: 'button[dcButton], a[dcButton]' })
export class Button {
  readonly variant = input<'primary' | 'secondary' | 'danger'>('primary');
}
