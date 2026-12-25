import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { DeviceStatus } from '../../shared/native/bridge';

@Component({
  selector: 'app-phone-settings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '',
})
export class PhoneSettings {
  readonly status = input.required<DeviceStatus>();
}
