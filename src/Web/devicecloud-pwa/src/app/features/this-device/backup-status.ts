import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { DeviceStatus } from '../../shared/native/bridge';

@Component({
  selector: 'app-backup-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '',
})
export class BackupStatus {
  readonly status = input.required<DeviceStatus>();
}
