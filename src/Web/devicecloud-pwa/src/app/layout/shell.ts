import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from '../core/auth/auth.service';
import { AppUpdate } from '../core/update/app-update';
import { Button } from '../shared/ui/button';
import { Notice } from '../shared/ui/notice';

/** Frame of the pages with a Session: header with the user, navigation (admin menu by role), notices and logout. */
@Component({
  selector: 'app-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, Button, Notice],
  template: `
    <a i18n class="sr-only focus:not-sr-only focus:absolute focus:start-2 focus:top-2 focus:z-10 focus:bg-white focus:p-2 dark:focus:bg-gray-900" href="#main">
      Saltar al contenido
    </a>
    <header class="border-b border-gray-200 bg-white dark:border-gray-800 dark:bg-gray-900">
      <div class="mx-auto flex max-w-5xl flex-wrap items-center gap-x-6 gap-y-2 px-4 py-3">
        <a i18n routerLink="/" class="font-semibold text-gray-900 no-underline dark:text-gray-100">Device Cloud</a>
        <nav i18n-aria-label aria-label="Principal" class="flex flex-1 flex-wrap gap-4">
          <a i18n routerLink="/" routerLinkActive="font-semibold" [routerLinkActiveOptions]="{ exact: true }" ariaCurrentWhenActive="page">Inicio</a>
          <a i18n routerLink="/devices" routerLinkActive="font-semibold" ariaCurrentWhenActive="page">Dispositivos</a>
          <a i18n routerLink="/tokens" routerLinkActive="font-semibold" ariaCurrentWhenActive="page">Tokens</a>
          <a i18n routerLink="/account" routerLinkActive="font-semibold" ariaCurrentWhenActive="page">Cuenta</a>
          @if (isAdmin()) {
            <a i18n routerLink="/admin" routerLinkActive="font-semibold" ariaCurrentWhenActive="page">Administración</a>
          }
        </nav>
        <div class="flex items-center gap-3">
          <span data-testid="user-display-name">{{ user()?.displayName }}</span>
          <button i18n class="dc-button dc-button-secondary" type="button" (click)="logout()">Cerrar sesión</button>
        </div>
      </div>
    </header>
    @if (updateAvailable()) {
      <div class="mx-auto mt-4 max-w-5xl px-4">
        <div class="dc-warning flex flex-wrap items-center justify-between gap-4">
          <p i18n>Hay una versión nueva</p>
          <button i18n dcButton variant="secondary" type="button" (click)="reload()">Recargar</button>
        </div>
      </div>
    }
    <dc-notice class="mx-auto max-w-5xl px-4" />
    <main id="main" tabindex="-1" class="mx-auto max-w-5xl px-4 py-6">
      <router-outlet />
    </main>
  `,
})
export class Shell {
  private readonly auth = inject(AuthService);
  private readonly update = inject(AppUpdate);

  protected readonly user = this.auth.user;
  protected readonly isAdmin = this.auth.isAdmin;
  protected readonly updateAvailable = this.update.available;

  protected logout(): void {
    void this.auth.logout();
  }

  protected reload(): void {
    this.update.reload();
  }
}
