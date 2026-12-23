import { Directive, input } from '@angular/core';

/** `<button dcButton>` or `<a dcButton>`: the look and the 44×44 px touch target of every action (pwa.md section 10.2). */
@Directive({
  selector: 'button[dcButton], a[dcButton]',
  host: {
    class: 'dc-button',
    '[class.dc-button-primary]': "variant() === 'primary'",
    '[class.dc-button-secondary]': "variant() === 'secondary'",
    '[class.dc-button-danger]': "variant() === 'danger'",
  },
})
export class Button {
  readonly variant = input<'primary' | 'secondary' | 'danger'>('primary');
}
