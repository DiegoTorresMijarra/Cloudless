import { ChangeDetectionStrategy, Component } from '@angular/core';

/** `/admin/health`: the health panel of the superadmin (issue 0168). */
@Component({
  selector: 'app-health-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n>Salud</h1>`,
})
export class HealthPage {}
