import { ChangeDetectionStrategy, Component } from '@angular/core';

/** `/admin/settings`: the business settings (issue 0167). */
@Component({
  selector: 'app-settings-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n>Ajustes</h1>`,
})
export class SettingsPage {}
