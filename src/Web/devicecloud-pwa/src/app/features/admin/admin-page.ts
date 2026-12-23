import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';

/** Entry of the administration area (`admin` and `superadmin`). Links to its pages; a `user` is offered none. */
@Component({
  selector: 'app-admin-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <h1 i18n>Administración</h1>
    <ul class="mt-4 flex flex-col gap-2">
      @if (isAdmin()) {
        <li><a i18n routerLink="/admin/users">Usuarios</a><ng-container i18n>: alta, invitaciones, roles y desactivación de cuentas.</ng-container></li>
        <li><a i18n routerLink="/admin/groups">Grupos</a><ng-container i18n>: grupos de usuarios y sus miembros.</ng-container></li>
      }
      @if (role() === 'admin') {
        <li><a i18n routerLink="/admin/assignments">Mis asignaciones</a><ng-container i18n>: los Espacios y usuarios que tienes asignados.</ng-container></li>
      }
    </ul>
    <p i18n class="dc-hint mt-4">Los Dispositivos y los Tokens de cada cuenta se ven desde su ficha de usuario. La instalación se gestionará aquí más adelante.</p>
  `,
})
export class AdminPage {
  private readonly auth = inject(AuthService);
  protected readonly role = computed(() => this.auth.user()?.role);
  protected readonly isAdmin = computed(() => this.role() === 'admin' || this.role() === 'superadmin');
}
