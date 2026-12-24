import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'app-bandwidth-section',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class BandwidthSection {
  readonly deviceId = input.required<string>();
  readonly editable = input(false);
}
