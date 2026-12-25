import { ChangeDetectionStrategy, Component } from '@angular/core';

@Component({
  selector: 'app-this-device-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n>Este móvil</h1>`,
})
export class ThisDevicePage {}
