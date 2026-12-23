import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/** Mass deletion of a Job waiting for its owner: notice, path list, confirm or reject (issue 0171). */
@Component({
  selector: 'app-pending-deletion-section',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class PendingDeletionSection {
  readonly jobId = input.required<string>();
}
