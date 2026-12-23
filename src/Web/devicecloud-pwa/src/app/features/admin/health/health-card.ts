import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { MaintenanceJob } from '../../../shared/api/health-api';
import { Button } from '../../../shared/ui/button';
import { DateTimePipe } from '../../../shared/ui/format';
import { HealthSource } from './health-source';

const MAINTENANCE: Readonly<Record<string, string>> = {
  retention: $localize`Retención de Versiones`,
  'trash-purge': $localize`Vaciado de la Papelera`,
  gc: $localize`Borrado de Blobs sin uso`,
  usage: $localize`Recuento del espacio usado`,
  reconcile: $localize`Conciliación del almacén`,
  'space-deletion': $localize`Borrado de Espacios`,
  reservations: $localize`Liberación de reservas de cuota`,
  'expire-uploads': $localize`Caducidad de subidas`,
  'clean-staging': $localize`Limpieza del staging`,
  'abandon-runs': $localize`Cierre de Ejecuciones abandonadas`,
  'reconcile-devices': $localize`Conciliación de Dispositivos`,
  'reconcile-reservations': $localize`Conciliación de reservas de copia`,
  'detect-overdue': $localize`Detección de Jobs atrasados`,
  'purge-run-entries': $localize`Purga del detalle de Ejecuciones`,
  'expire-pending-deletions': $localize`Caducidad de borrados pendientes`,
};

/** A card of the health panel: its data, the error of its own query and the maintenance of its module. */
@Component({
  selector: 'app-health-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, DateTimePipe],
  host: { class: 'dc-card block min-w-0 break-words' },
  template: `
    <h2 tabindex="-1">{{ heading() }}</h2>
    @if (source().loadedAt(); as time) {
      <p i18n class="dc-hint" data-testid="health-time">Actualizado: {{ time | dcDate }}</p>
    }

    @if (source().error(); as error) {
      <div class="dc-alert mt-3">
        @if (source().data() === null) {
          <p i18n>No se pudo cargar: {{ error.text }}</p>
        } @else {
          <p i18n>No se pudo actualizar: {{ error.text }}. Se muestran los datos anteriores.</p>
        }
        <button
          i18n
          dcButton
          variant="secondary"
          type="button"
          class="mt-2"
          [attr.aria-disabled]="source().loading()"
          (click)="retry.emit()"
        >
          Reintentar
        </button>
      </div>
    } @else if (source().data() === null) {
      <p i18n class="dc-hint mt-3">Cargando…</p>
    }

    <ng-content />

    @if (maintenance(); as jobs) {
      <h3 i18n class="mt-4 font-semibold">Mantenimiento</h3>
      <ul class="mt-1 flex flex-col gap-1">
        @for (job of jobs; track job.kind) {
          <li [attr.data-kind]="job.kind">
            <span class="font-medium">{{ label(job.kind) }}: </span>
            @if (job.running) {
              <ng-container i18n>En curso</ng-container>
            } @else if (!job.lastRun) {
              <span aria-hidden="true">— </span><ng-container i18n>Nunca se ha ejecutado</ng-container>
            } @else if (job.lastRun.status === 'Failed') {
              <strong><span aria-hidden="true">✖ </span><ng-container i18n>Falló</ng-container></strong>
              <span class="dc-hint"> ({{ job.lastRun.startedAt | dcDate }})</span>
            } @else {
              <ng-container i18n>Correcta</ng-container>
              <span class="dc-hint"> ({{ job.lastRun.startedAt | dcDate }})</span>
            }
          </li>
        }
      </ul>
    }
  `,
})
export class HealthCard {
  readonly heading = input.required<string>();
  readonly source = input.required<HealthSource<unknown>>();
  readonly maintenance = input<readonly MaintenanceJob[] | null>(null);
  readonly retry = output<void>();

  protected label(kind: string): string {
    return MAINTENANCE[kind] ?? kind;
  }
}
