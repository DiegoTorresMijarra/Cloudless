import { ChangeDetectionStrategy, Component } from '@angular/core';

@Component({
  selector: 'app-install-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n>Instalar el agente</h1>`,
})
export class InstallPage {}
