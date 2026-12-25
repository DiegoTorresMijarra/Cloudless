import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router } from '@angular/router';
import { EMPTY, catchError, filter, map } from 'rxjs';
import { versionMismatch } from '../core/update/app-version';
import { AgentReleaseApi } from '../shared/api/agent-release-api';
import { SHELL } from '../shared/native/shell';

/**
 * Non-blocking notice of the Android app when its version and the one of the server differ. Not in «Este móvil»: there
 * only the plugin says whether there is a new version.
 */
@Component({
  selector: 'app-version-notice',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (message(); as message) {
      <div class="mx-auto mt-4 max-w-5xl px-4">
        <p role="status" class="dc-warning">{{ message }}</p>
      </div>
    }
  `,
})
export class AppVersionNotice {
  private readonly shell = inject(SHELL);
  private readonly router = inject(Router);
  private readonly url = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map((event) => event.urlAfterRedirects),
    ),
    { initialValue: this.router.url },
  );
  private readonly serverVersion = toSignal(
    this.shell.native
      ? inject(AgentReleaseApi)
          .catalog()
          .pipe(
            map((catalog) => catalog.version),
            catchError(() => EMPTY),
          )
      : EMPTY,
    { initialValue: null },
  );

  protected readonly message = computed(() => {
    if (this.url().split('?')[0] === '/this-device') return '';
    switch (versionMismatch(this.shell.appVersion, this.serverVersion())) {
      case 'app_outdated':
        return $localize`Actualiza la app`;
      case 'server_outdated':
        return $localize`El servidor tiene una versión anterior: algunas funciones pueden fallar`;
      default:
        return '';
    }
  });
}
