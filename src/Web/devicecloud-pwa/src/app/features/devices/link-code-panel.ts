import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { IssuedLinkCode } from '../../shared/api/device-api';

@Component({
  selector: 'app-link-code-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<section></section>`,
})
export class LinkCodePanel {
  readonly code = input.required<IssuedLinkCode>();
  readonly deviceName = input<string | null>(null);
  readonly regenerate = output<void>();
  readonly dismiss = output<void>();
}
