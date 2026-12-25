import { ChangeDetectionStrategy, Component } from '@angular/core';

@Component({
  selector: 'app-unlink-device-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n>Desvincular este móvil</h1>`,
})
export class UnlinkDevicePage {}
