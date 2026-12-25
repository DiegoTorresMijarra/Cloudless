import { ChangeDetectionStrategy, Component } from '@angular/core';

@Component({
  selector: 'app-unlink-local-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1 i18n tabindex="-1">Desvincular este móvil</h1>`,
})
export class UnlinkLocalPage {}
