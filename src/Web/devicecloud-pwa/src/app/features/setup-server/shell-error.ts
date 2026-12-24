import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { BROWSER_LOCATION } from '../../core/browser';
import { AuthLayout } from '../../shared/ui/auth-layout';
import { describeBridgeError } from '../../core/http/error-messages';

/** Shown instead of the application when the Android app cannot tell its configuration. */
@Component({
  selector: 'app-shell-error',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AuthLayout],
  template: `
    <app-auth-layout>
      <h1 i18n>No se pudo iniciar la app</h1>
      <p role="alert" class="dc-alert mt-4">{{ message() }}</p>
      <button i18n class="dc-button dc-button-primary mt-4" type="button" (click)="retry()">Reintentar</button>
    </app-auth-layout>
  `,
})
export class ShellError {
  readonly code = input.required<string>();
  private readonly location = inject(BROWSER_LOCATION);

  protected readonly message = computed(() =>
    this.code() === 'bridge_unsupported'
      ? describeBridgeError('bridge_unsupported')
      : $localize`No se pudo leer la configuración de la app. Ciérrala y vuelve a abrirla.`,
  );

  protected retry(): void {
    this.location.reload();
  }
}
