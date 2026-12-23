import { ChangeDetectionStrategy, Component } from '@angular/core';

/** `/admin/quotas` (issue 0165). */
@Component({
  selector: 'app-quotas-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n>Cuotas</h1>`,
})
export class QuotasPage {}
