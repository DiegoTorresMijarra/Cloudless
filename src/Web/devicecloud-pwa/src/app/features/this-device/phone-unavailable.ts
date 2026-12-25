import { RouterLink } from '@angular/router';
import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { describeBridgeError } from '../../core/http/error-messages';
import { Button } from '../../shared/ui/button';
import { Situation, ThisPhone } from './this-phone';

/** The situations in which no page of «Este móvil» can act on the credential. */
@Component({
  selector: 'app-phone-unavailable',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, RouterLink],
  template: `
    @let s = situation();
    @switch (s.kind) {
      @case ('loading') {
        <p i18n class="dc-hint mt-4">Cargando…</p>
      }
      @case ('other_account') {
        <p i18n class="dc-warning mt-4">
          Este móvil hace copias para otra cuenta. Solo esa persona puede revincularlo, o desvincularlo también en la web.
        </p>
        <a i18n class="dc-touch mt-2 underline" routerLink="/setup/server/unlink">Desvincular solo en este móvil</a>
      }
      @default {
        <p class="dc-warning mt-4">
          @if (s.kind === 'bridge_error') {
            {{ bridgeText(s.code) }}
          } @else if (s.kind === 'unverified') {
            <ng-container i18n>No se ha podido comprobar de qué cuenta es este móvil. Vuelve a intentarlo con conexión.</ng-container>
          } @else {
            <ng-container i18n>No se puede leer el estado de la vinculación. Vuelve a intentarlo.</ng-container>
          }
        </p>
        <button i18n dcButton variant="secondary" class="mt-4" type="button" (click)="retry()">Reintentar</button>
      }
    }
  `,
})
export class PhoneUnavailable {
  private readonly phone = inject(ThisPhone);
  readonly situation = input.required<Situation>();

  protected readonly bridgeText = (code: string | null) => describeBridgeError(code);

  protected retry(): void {
    void this.phone.refresh();
  }
}
