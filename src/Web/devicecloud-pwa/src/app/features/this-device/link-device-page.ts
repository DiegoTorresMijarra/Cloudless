import { ChangeDetectionStrategy, Component } from '@angular/core';

@Component({
  selector: 'app-link-device-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n>Vincular este móvil</h1>`,
})
export class LinkDevicePage {}
