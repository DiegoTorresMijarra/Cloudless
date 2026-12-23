import { ChangeDetectionStrategy, Component } from '@angular/core';

/** `/admin/audit` (issue 0166). */
@Component({
  selector: 'app-audit-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n>Auditoría</h1>`,
})
export class AuditPage {}
