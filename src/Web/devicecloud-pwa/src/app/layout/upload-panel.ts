import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { UploadIntake } from '../core/upload/upload-intake';
import { UploadDisplayState, UploadItem, UploadQueue } from '../core/upload/upload-queue';
import { Button } from '../shared/ui/button';
import { BytesPipe } from '../shared/ui/format';

const STATES: Readonly<Record<UploadDisplayState, string>> = {
  pending: $localize`Preparando`,
  queued: $localize`En cola`,
  uploading: $localize`Subiendo`,
  finishing: $localize`Guardando`,
  done: $localize`Subido`,
  failed: $localize`Error`,
  conflict: $localize`En conflicto`,
  paused: $localize`En pausa`,
  offline: $localize`Sin conexión`,
};

/** The upload queue, under the notices of the shell. */
@Component({
  selector: 'dc-upload-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, BytesPipe],
  template: `
    @if (rows().length > 0 || summary().skipped > 0) {
      <section i18n-aria-label aria-label="Subidas" class="mt-4 rounded-md border border-gray-200 p-3 dark:border-gray-800">
        @let totals = summary();
        <div class="flex flex-wrap items-center gap-2">
          <h2 i18n class="me-auto font-semibold">Subidas</h2>
          <button i18n dcButton variant="secondary" type="button" (click)="queue.pauseAll()">Pausar todo</button>
          <button i18n dcButton variant="secondary" type="button" (click)="queue.resumeAll()">Reanudar todo</button>
          <button i18n dcButton variant="secondary" type="button" (click)="queue.cancelAll()">Cancelar todo</button>
          <button i18n dcButton variant="secondary" type="button" (click)="queue.clearFinished()">Quitar terminadas</button>
        </div>
        <p class="mt-2 text-sm">
          <ng-container i18n>{{ totals.done }} de {{ totals.total }} ficheros</ng-container>
          · <ng-container i18n>{{ totals.sentBytes | dcBytes }} de {{ totals.totalBytes | dcBytes }}</ng-container>
          @if (totals.failed) {
            · <ng-container i18n>{{ totals.failed }} con errores</ng-container>
          }
          @if (totals.cancelled) {
            · <ng-container i18n>{{ totals.cancelled }} cancelados</ng-container>
          }
          @if (totals.skipped === 1) {
            · <ng-container i18n>1 omitido</ng-container>
          } @else if (totals.skipped) {
            · <ng-container i18n>{{ totals.skipped }} omitidos</ng-container>
          }
          @if (totals.bytesPerSecond !== null) {
            · <ng-container i18n>{{ totals.bytesPerSecond | dcBytes }}/s</ng-container>
            · <ng-container i18n>quedan {{ totals.secondsLeft }} s</ng-container>
          }
        </p>
        <ul class="mt-2 max-h-72 overflow-y-auto">
          @for (row of rows(); track row.item.key) {
            <li class="flex flex-wrap items-center gap-2 border-t border-gray-200 py-2 dark:border-gray-800">
              <div class="min-w-0 flex-1">
                <p class="truncate">{{ row.item.name }}</p>
                <progress class="w-full" [attr.aria-label]="row.progressLabel" [value]="row.item.sent" [max]="row.item.size || 1"></progress>
                <p class="text-sm">
                  {{ row.state }}
                  @if (row.item.message) {
                    · {{ row.item.message }}
                  }
                  @if (row.item.finalName) {
                    · <ng-container i18n>guardado como {{ row.item.finalName }}</ng-container>
                  }
                </p>
              </div>
              <!-- One button for both, so the keyboard focus stays on it. -->
              @if (row.pausable || row.item.state === 'paused') {
                <button dcButton variant="secondary" type="button" [attr.aria-label]="row.toggleLabel" (click)="toggle(row.item)">
                  {{ row.toggleText }}
                </button>
              }
              @if (row.item.canRetry) {
                <button i18n dcButton variant="secondary" type="button" [attr.aria-label]="row.retryLabel" (click)="retry(row.item)">Reintentar</button>
              }
              @if (row.item.state === 'done' || row.item.state === 'failed') {
                <button i18n dcButton variant="secondary" type="button" [attr.aria-label]="row.removeLabel" (click)="queue.cancel(row.item.key)">Quitar</button>
              } @else {
                <button i18n dcButton variant="secondary" type="button" [attr.aria-label]="row.cancelLabel" (click)="queue.cancel(row.item.key)">Cancelar</button>
              }
            </li>
          }
        </ul>
      </section>
    }
  `,
})
export class UploadPanel {
  protected readonly queue = inject(UploadQueue);
  private readonly intake = inject(UploadIntake);
  protected readonly summary = this.queue.summary;
  protected readonly rows = computed(() => this.queue.items().map(toRow));

  /** A name taken in the meantime goes back to the conflict dialog. */
  protected retry(item: UploadItem): void {
    if (item.state === 'conflict') void this.intake.resolve(item.key);
    else this.queue.retry(item.key);
  }

  protected toggle(item: UploadItem): void {
    if (item.state === 'paused') this.queue.resume(item.key);
    else this.queue.pause(item.key);
  }
}

function toRow(item: UploadItem) {
  const name = item.name;
  return {
    item,
    state: STATES[item.state],
    pausable: item.state === 'uploading' || item.state === 'queued' || item.state === 'pending' || item.state === 'offline',
    progressLabel: $localize`Progreso de ${name}:name:`,
    toggleText: item.state === 'paused' ? $localize`Reanudar` : $localize`Pausar`,
    toggleLabel: item.state === 'paused' ? $localize`Reanudar ${name}:name:` : $localize`Pausar ${name}:name:`,
    retryLabel: $localize`Reintentar ${name}:name:`,
    cancelLabel: $localize`Cancelar ${name}:name:`,
    removeLabel: $localize`Quitar ${name}:name:`,
  };
}
