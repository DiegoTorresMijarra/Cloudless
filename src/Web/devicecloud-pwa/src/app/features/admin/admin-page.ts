import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Entry of the administration area (`admin` and `superadmin`). Its pages arrive with the following issues. */
@Component({
  selector: 'app-admin-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1>Administración</h1>
    <p class="mt-2">Aquí se gestionarán los usuarios, los Dispositivos y la instalación.</p>
  `,
})
export class AdminPage {}
