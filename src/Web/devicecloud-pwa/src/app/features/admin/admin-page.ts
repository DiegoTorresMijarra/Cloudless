import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';

/** Entry of the administration area (`admin` and `superadmin`). Links to its pages; a `user` is offered none. */
@Component({
  selector: 'app-admin-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <h1>Administración</h1>
    <ul class="mt-4 flex flex-col gap-2">
      @if (isAdmin()) {
        <li><a routerLink="/admin/users">Usuarios</a>: alta, invitaciones, roles y desactivación de cuentas.</li>
        <li><a routerLink="/admin/groups">Grupos</a>: grupos de usuarios y sus miembros.</li>
      }
      @if (role() === 'admin') {
        <li><a routerLink="/admin/assignments">Mis asignaciones</a>: los Espacios y usuarios que tienes asignados.</li>
      }
    </ul>
    <p class="dc-hint mt-4">Los Dispositivos y los Tokens de cada cuenta se ven desde su ficha de usuario. La instalación se gestionará aquí más adelante.</p>
  `,
})
export class AdminPage {
  private readonly auth = inject(AuthService);
  protected readonly role = computed(() => this.auth.user()?.role);
  protected readonly isAdmin = computed(() => this.role() === 'admin' || this.role() === 'superadmin');
}
