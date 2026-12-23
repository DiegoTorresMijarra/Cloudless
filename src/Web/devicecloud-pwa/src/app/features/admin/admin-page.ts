import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { adminMenu } from '../../core/navigation/admin-menu';

/** Menu of the administration area: the pages of the role. On a phone it is the way into them. */
@Component({
  selector: 'app-admin-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <h1 i18n>Administración</h1>
    <ul class="mt-4 flex flex-col gap-2">
      @for (entry of entries(); track entry.link) {
        <li>
          <a class="dc-touch" [routerLink]="entry.link">{{ entry.label }}</a>
          <p class="dc-hint">{{ entry.description }}</p>
        </li>
      }
    </ul>
    <p i18n class="dc-hint mt-4">Los Dispositivos y los Tokens de cada cuenta se ven desde su ficha de usuario.</p>
  `,
})
export class AdminPage {
  private readonly auth = inject(AuthService);
  protected readonly entries = computed(() => adminMenu(this.auth.user()?.role));
}
