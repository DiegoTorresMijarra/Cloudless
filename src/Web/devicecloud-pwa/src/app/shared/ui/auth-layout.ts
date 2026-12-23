import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Frame of the pages without a Session (first start, login, invitation, callback). */
@Component({
  selector: 'app-auth-layout',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <main id="main" class="flex min-h-dvh items-start justify-center px-4 py-12 sm:items-center">
      <div class="dc-card w-full max-w-md">
        <p i18n class="mb-6 text-sm font-semibold tracking-wide text-gray-600 dark:text-gray-300">Device Cloud</p>
        <ng-content />
      </div>
    </main>
  `,
})
export class AuthLayout {}
