import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';
import { ApprovalCounter } from '../core/approvals/approval-counter';
import { AuthService } from '../core/auth/auth.service';
import { ConnectivityService } from '../core/connectivity/connectivity.service';
import { adminMenu } from '../core/navigation/admin-menu';
import { AppUpdate } from '../core/update/app-update';
import { Button } from '../shared/ui/button';
import { closeDialogsOnSignOut } from '../shared/ui/close-dialogs-on-sign-out';
import { Notice } from '../shared/ui/notice';
import { AppVersionNotice } from './app-version-notice';
import { SHELL } from '../shared/native/shell';
import { SecurityNotices } from './security-notices';
import { UploadPanel } from './upload-panel';

/**
 * Frame of the pages with a Session: header, navigation by role (plus «Este móvil» in the Android app), "Sin conexión"
 * band, notices and logout.
 */
@Component({
  selector: 'app-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, Button, Notice, UploadPanel, AppVersionNotice],
  // A file dropped outside a drop zone would make the browser leave the application to open it.
  host: { '(window:dragover)': 'refuseFiles($event)', '(window:drop)': 'refuseFiles($event)' },
  template: `
    <a i18n class="sr-only focus:not-sr-only focus:absolute focus:start-2 focus:top-2 focus:z-10 focus:bg-white focus:p-2 dark:focus:bg-gray-900" href="#main">
      Saltar al contenido
    </a>
    <header class="border-b border-gray-200 bg-white dark:border-gray-800 dark:bg-gray-900">
      <div class="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-x-6 gap-y-2 px-4 py-3">
        <a i18n routerLink="/files" class="dc-touch font-semibold text-gray-900 no-underline dark:text-gray-100">Device Cloud</a>
        <div class="flex items-center gap-3">
          <span data-testid="user-display-name">{{ user()?.displayName }}</span>
          <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="!online() && !native" (click)="logout()">Cerrar sesión</button>
        </div>
      </div>
    </header>
    <div role="status">
      @if (!online()) {
        <div i18n class="dc-offline" data-testid="offline-band">Sin conexión</div>
      }
    </div>
    <div class="mx-auto max-w-7xl md:flex">
      <!-- One navigation: bottom bar on a phone, sidebar from md up (the entries under another one only there). -->
      <nav
        i18n-aria-label
        aria-label="Principal"
        class="fixed inset-x-0 bottom-0 z-10 border-t border-gray-200 bg-white md:static md:w-56 md:shrink-0 md:border-t-0 md:py-4 md:ps-2 dark:border-gray-800 dark:bg-gray-900 md:dark:bg-transparent md:bg-transparent"
      >
        <ul class="flex md:flex-col">
          <li class="flex-1">
            <a i18n class="dc-nav-link" routerLink="/files" routerLinkActive="dc-nav-active" ariaCurrentWhenActive="page">Archivos</a>
          </li>
          <li class="flex-1">
            <a i18n class="dc-nav-link" routerLink="/devices" routerLinkActive="dc-nav-active" ariaCurrentWhenActive="page">Dispositivos</a>
          </li>
          <li class="flex-1">
            <a class="dc-nav-link" routerLink="/approvals" routerLinkActive="dc-nav-active" ariaCurrentWhenActive="page">
              <span i18n>Aprobaciones</span>
              @if (pending(); as count) {
                {{ ' ' }}<span class="dc-badge ms-1">{{ count }}</span>{{ ' ' }}<span i18n class="sr-only">{count, plural, =1 {pendiente} other {pendientes}}</span>
              }
            </a>
          </li>
          <li class="flex-1">
            <a i18n class="dc-nav-link" routerLink="/account" routerLinkActive="dc-nav-active" ariaCurrentWhenActive="page">Cuenta</a>
            <ul class="hidden md:block md:ps-4">
              <li><a i18n class="dc-nav-link" routerLink="/tokens" routerLinkActive="dc-nav-active" ariaCurrentWhenActive="page">Tokens</a></li>
            </ul>
          </li>
          @if (native) {
            <li class="flex-1">
              <a i18n class="dc-nav-link" routerLink="/this-device" routerLinkActive="dc-nav-active" ariaCurrentWhenActive="page">Este móvil</a>
            </li>
          }
          @if (isAdmin()) {
            <li class="flex-1">
              <a i18n class="dc-nav-link" routerLink="/admin" routerLinkActive="dc-nav-active" [ariaCurrentWhenActive]="true">Administración</a>
              <ul class="hidden md:block md:ps-4">
                @for (entry of adminEntries(); track entry.link) {
                  <li><a class="dc-nav-link" [routerLink]="entry.link" routerLinkActive="dc-nav-active" ariaCurrentWhenActive="page">{{ entry.label }}</a></li>
                }
              </ul>
            </li>
          }
        </ul>
      </nav>
      <div class="min-w-0 flex-1 pb-20 md:pb-0">
        @if (updateAvailable()) {
          <div class="mx-auto mt-4 max-w-5xl px-4">
            <div class="dc-warning flex flex-wrap items-center justify-between gap-4">
              <p i18n>Hay una versión nueva</p>
              <button i18n dcButton variant="secondary" type="button" (click)="reload()">Recargar</button>
            </div>
          </div>
        }
        <dc-notice class="mx-auto max-w-5xl px-4" />
        <app-version-notice />
        <!-- Outside the fieldset: pausing and cancelling also work without connection. -->
        <dc-upload-panel class="mx-auto block max-w-5xl px-4" />
        <!-- Without connection every control of the page is disabled at once; links keep working. «Este móvil» decides
             for itself: unlinking only on this phone needs no server. -->
        <fieldset class="min-w-0" [disabled]="!online() && !onThisDevice()">
          <main id="main" tabindex="-1" class="mx-auto max-w-5xl px-4 py-6">
            <router-outlet />
          </main>
        </fieldset>
      </div>
    </div>
  `,
})
export class Shell {
  private readonly auth = inject(AuthService);
  private readonly update = inject(AppUpdate);

  protected readonly user = this.auth.user;
  private readonly approvals = inject(ApprovalCounter);
  /** Pending requests plus the unseen rejections of the superadmin (issue 0306). */
  protected readonly pending = computed(() => this.approvals.pending() + this.approvals.rejectedBySuperadmin());
  protected readonly isAdmin = this.auth.isAdmin;
  protected readonly updateAvailable = this.update.available;
  protected readonly online = inject(ConnectivityService).online;
  /** The Android app keeps tokens on the device: signing out must work without network. */
  protected readonly native = inject(SHELL).native;
  protected readonly adminEntries = computed(() => adminMenu(this.user()?.role));
  private readonly router = inject(Router);
  private readonly url = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map((event) => event.urlAfterRedirects),
    ),
    { initialValue: this.router.url },
  );
  protected readonly onThisDevice = computed(() => this.native && /^\/this-device([/?#]|$)/.test(this.url()));

  constructor() {
    closeDialogsOnSignOut();
    const notices = inject(SecurityNotices);
    const userId = computed(() => this.user()?.id ?? null);
    // The shell exists whenever there is a Session, however it started (login or restore on reload).
    effect(() => {
      const id = userId();
      untracked(() => {
        notices.watch(id);
        this.approvals.watch(id);
      });
    });
    inject(DestroyRef).onDestroy(() => {
      notices.watch(null);
      this.approvals.watch(null);
    });
  }

  protected refuseFiles(event: DragEvent): void {
    if (event.defaultPrevented || !event.dataTransfer?.types.includes('Files')) return;
    event.preventDefault();
    if (event.type === 'dragover') event.dataTransfer.dropEffect = 'none';
  }

  protected logout(): void {
    void this.auth.logout();
  }

  protected reload(): void {
    this.update.reload();
  }
}
