import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';

/** Entry of the administration area (`admin` and `superadmin`). Links to its pages. */
@Component({
  selector: 'app-admin-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <h1>Administración</h1>
    <ul class="mt-4 flex flex-col gap-2">
      <li><a routerLink="/admin/users">Usuarios</a>: alta, invitaciones, roles y desactivación de cuentas.</li>
    </ul>
    <p class="dc-hint mt-4">Los Dispositivos y los Tokens de cada cuenta se ven desde su ficha de usuario. La instalación se gestionará aquí más adelante.</p>
  `,
})
export class AdminPage {}
