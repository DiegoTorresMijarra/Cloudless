import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { AuthService } from '../../core/auth/auth.service';

/** Home of a signed in user. The Espacios arrive with their own epic. */
@Component({
  selector: 'app-home-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1 i18n>Hola, {{ user()?.displayName }}</h1>
    <p i18n class="mt-2">Has iniciado sesión en Device Cloud.</p>
  `,
})
export class HomePage {
  protected readonly user = inject(AuthService).user;
}
