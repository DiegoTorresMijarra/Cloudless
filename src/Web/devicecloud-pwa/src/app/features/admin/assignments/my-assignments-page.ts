import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AdminAssignmentsPanel } from './admin-assignments-panel';

/** `/admin/assignments`: the Espacios and users assigned to the signed-in admin, read-only (issue 0095). */
@Component({
  selector: 'app-my-assignments-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, AdminAssignmentsPanel],
  template: `
    <p><a routerLink="/admin">Volver a Administración</a></p>
    <h1 class="mt-2">Mis asignaciones</h1>
    <p class="dc-hint mt-2">Solo el superadmin puede cambiar estas asignaciones.</p>
    <app-admin-assignments-panel [adminId]="null" />
  `,
})
export class MyAssignmentsPage {}
