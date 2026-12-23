import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ActiveReservation } from '../../../shared/api/quota-api';
import { formatBytes } from '../../../shared/ui/format';

/** Confirmation of «Cancelar Ejecución» (issue 0165): what it frees and what lasts. Closes with `true` to cancel. */
@Component({
  selector: 'app-cancel-run-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <div class="dc-dialog max-h-[90vh] overflow-y-auto">
      <h2 i18n id="cancel-run-title">Cancelar la Ejecución</h2>
      <div class="mt-2 grid gap-2" id="cancel-run-message">
        <p i18n>Solo se libera lo que retiene esta Ejecución: {{ held }} en «{{ data.spaceName }}».</p>
        <p i18n>El agente puede abrir otra Ejecución y volver a reservar. Para que dure, ajusta la cuota o revoca el Dispositivo.</p>
      </div>
      <ul class="mt-3 grid gap-1">
        <li><a i18n [routerLink]="['/admin/spaces', data.spaceId]" (click)="answer(false)">Ajustar la cuota del Espacio</a></li>
        <li><a i18n [routerLink]="['/admin/users', data.userId, 'devices']" (click)="answer(false)">Revocar el Dispositivo</a></li>
      </ul>
      <div class="mt-6 flex flex-wrap justify-end gap-3">
        <button i18n type="button" class="dc-button dc-button-secondary" cdkFocusInitial (click)="answer(false)">Volver</button>
        <button i18n type="button" class="dc-button dc-button-danger" (click)="answer(true)">Cancelar Ejecución</button>
      </div>
    </div>
  `,
})
export class CancelRunDialog {
  protected readonly data = inject<ActiveReservation>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<boolean>>(DialogRef);
  protected readonly held = formatBytes(this.data.remainingBytes);

  protected answer(confirmed: boolean): void {
    this.ref.close(confirmed);
  }
}
