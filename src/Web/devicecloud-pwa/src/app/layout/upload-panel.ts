import { ChangeDetectionStrategy, Component, ElementRef, computed, inject, signal } from '@angular/core';
import { UploadIntake } from '../core/upload/upload-intake';
import { UploadDisplayState, UploadItem, UploadQueue } from '../core/upload/upload-queue';
import { Button } from '../shared/ui/button';
import { BytesPipe } from '../shared/ui/format';
import { VirtualList, VirtualListItem } from '../shared/ui/virtual-list';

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
  imports: [Button, BytesPipe, VirtualList, VirtualListItem],
  template: `
    @if (keys().length > 0 || summary().skipped > 0 || keepOpen()) {
      <section i18n-aria-label aria-label="Subidas" class="mt-4 rounded-md border border-gray-200 p-3 dark:border-gray-800">
        @let totals = summary();
        <div class="flex flex-wrap items-center gap-2">
          <h2 i18n class="me-auto font-semibold" tabindex="-1">Subidas</h2>
          <button i18n dcButton variant="secondary" type="button" (click)="queue.pauseAll()">Pausar todo</button>
          <button i18n dcButton variant="secondary" type="button" (click)="queue.resumeAll()">Reanudar todo</button>
          <button i18n dcButton variant="secondary" type="button" (click)="queue.cancelAll()">Cancelar todo</button>
          <button i18n dcButton variant="secondary" type="button" (click)="clearFinished()">Quitar terminadas</button>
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
            @if (totals.secondsLeft !== null) {
              · <ng-container i18n>quedan {{ totals.secondsLeft }} s</ng-container>
            }
          }
        </p>
        <dc-virtual-list class="mt-2" i18n-label label="Ficheros en la cola" [items]="keys()" [key]="rowKey" [itemSize]="152" [maxHeight]="304">
          <ng-template dcVirtualListItem let-key>
            @if (row(key); as row) {
              <div class="flex h-full w-full flex-wrap content-center items-center gap-x-2 border-t border-gray-200 dark:border-gray-800">
                <div class="min-w-0 flex-1 basis-full sm:basis-0">
                  <p class="truncate">{{ row.item.name }}</p>
                  <progress class="w-full" [attr.aria-label]="row.progressLabel" [value]="row.item.sent" [max]="row.item.size || 1"></progress>
                  <p class="line-clamp-2 text-sm">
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
                <button dcButton variant="secondary" type="button" [attr.data-remove]="row.item.key" [attr.aria-label]="row.removeLabel" (click)="remove(row.item.key)">
                  {{ row.removeText }}
                </button>
              </div>
            }
          </ng-template>
        </dc-virtual-list>
      </section>
    }
  `,
})
export class UploadPanel {
  protected readonly queue = inject(UploadQueue);
  private readonly intake = inject(UploadIntake);
  protected readonly summary = this.queue.summary;
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  /** The list only changes with the files in it, not with their progress. */
  protected readonly rowKey = (key: string) => key;
  protected readonly keys = computed(() => this.queue.items().map((i) => i.key), {
    equal: (a, b) => a.length === b.length && a.every((key, i) => key === b[i]),
  });
  private readonly byKey = computed(() => new Map(this.queue.items().map((i) => [i.key, i])));
  /** Keeps the panel, and the focus on its title, after its last row was removed. */
  protected readonly keepOpen = signal(false);

  protected row(key: string) {
    const item = this.byKey().get(key);
    return item && toRow(item);
  }

  /** The button goes with its row: the focus moves first, to the next row or else to the title. */
  protected remove(key: string): void {
    const keys = this.keys();
    const next = keys[keys.indexOf(key) + 1];
    const buttons = [...this.host.nativeElement.querySelectorAll<HTMLElement>('[data-remove]')];
    const target = buttons.find((b) => b.dataset['remove'] === next);
    if (!target) this.keepOpen.set(true);
    (target ?? this.host.nativeElement.querySelector('h2'))?.focus();
    this.queue.cancel(key);
  }

  protected clearFinished(): void {
    this.keepOpen.set(false);
    this.queue.clearFinished();
  }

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
    ...(item.state === 'done' || item.state === 'failed'
      ? { removeText: $localize`Quitar`, removeLabel: $localize`Quitar ${name}:name:` }
      : { removeText: $localize`Cancelar`, removeLabel: $localize`Cancelar ${name}:name:` }),
  };
}
