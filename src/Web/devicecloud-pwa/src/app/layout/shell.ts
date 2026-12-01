import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from '../core/auth/auth.service';
import { NoticeService } from '../core/notice/notice.service';

/** Frame of the pages with a Session: header with the user, navigation (admin menu by role), notices and logout. */
@Component({
  selector: 'app-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <a class="sr-only focus:not-sr-only focus:absolute focus:start-2 focus:top-2 focus:z-10 focus:bg-white focus:p-2 dark:focus:bg-gray-900" href="#main">
      Saltar al contenido
    </a>
    <header class="border-b border-gray-200 bg-white dark:border-gray-800 dark:bg-gray-900">
      <div class="mx-auto flex max-w-5xl flex-wrap items-center gap-x-6 gap-y-2 px-4 py-3">
        <a routerLink="/" class="font-semibold text-gray-900 no-underline dark:text-gray-100">Device Cloud</a>
        <nav aria-label="Principal" class="flex flex-1 flex-wrap gap-4">
          <a routerLink="/" routerLinkActive="font-semibold" [routerLinkActiveOptions]="{ exact: true }" ariaCurrentWhenActive="page">Inicio</a>
          <a routerLink="/devices" routerLinkActive="font-semibold" ariaCurrentWhenActive="page">Dispositivos</a>
          <a routerLink="/tokens" routerLinkActive="font-semibold" ariaCurrentWhenActive="page">Tokens</a>
          <a routerLink="/account" routerLinkActive="font-semibold" ariaCurrentWhenActive="page">Cuenta</a>
          @if (isAdmin()) {
            <a routerLink="/admin" routerLinkActive="font-semibold" ariaCurrentWhenActive="page">Administración</a>
          }
        </nav>
        <div class="flex items-center gap-3">
          <span data-testid="user-display-name">{{ user()?.displayName }}</span>
          <button class="dc-button dc-button-secondary" type="button" (click)="logout()">Cerrar sesión</button>
        </div>
      </div>
    </header>
    <div class="mx-auto max-w-5xl px-4" role="status" aria-live="polite">
      @if (notice(); as notice) {
        <div class="dc-status mt-4 flex items-start justify-between gap-4">
          <p>{{ notice }}</p>
          <button type="button" class="px-2" aria-label="Cerrar aviso" (click)="dismiss()">×</button>
        </div>
      }
    </div>
    <main id="main" tabindex="-1" class="mx-auto max-w-5xl px-4 py-6">
      <router-outlet />
    </main>
  `,
})
export class Shell {
  private readonly auth = inject(AuthService);
  private readonly notices = inject(NoticeService);

  protected readonly user = this.auth.user;
  protected readonly isAdmin = this.auth.isAdmin;
  protected readonly notice = this.notices.message;

  protected logout(): void {
    void this.auth.logout();
  }

  protected dismiss(): void {
    this.notices.dismiss();
  }
}
