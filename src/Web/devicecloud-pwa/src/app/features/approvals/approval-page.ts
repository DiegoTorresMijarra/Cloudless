import { ChangeDetectionStrategy, Component } from '@angular/core';

/** `/approvals/:id` (issue 0292). */
@Component({ selector: 'app-approval-page', changeDetection: ChangeDetectionStrategy.OnPush, template: '' })
export class ApprovalPage {
  canLeave(): boolean | Promise<boolean> {
    return true;
  }
}
