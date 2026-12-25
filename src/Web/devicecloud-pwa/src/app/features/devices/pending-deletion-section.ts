import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, OnInit, afterNextRender, inject, input, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { BackupApi, ConfirmResult, PendingDeletion, PendingDeletionItem } from '../../shared/api/backup-api';
import { Button } from '../../shared/ui/button';
import { formatDateTime } from '../../shared/ui/format';
import { expiryText, pendingCountText, skippedReasonText } from './pending-deletion-labels';

const PAGE = 100;

interface Outcome {
  readonly trashed: number;
  readonly skipped: readonly { reason: string; count: number }[];
  /** Files the server neither sent nor lists as skipped: they were already gone. */
  readonly gone: number;
}

/** Mass deletion of a Job waiting for its owner: notice, path list, confirm or reject (issue 0171). Only for the owner. */
@Component({
  selector: 'app-pending-deletion-section',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    @if (loadError()) {
      <p class="dc-alert mt-4" role="alert">{{ loadError() }}</p>
    }
    @if (message()) {
      <p class="dc-warning mt-4" tabindex="-1" data-testid="pending-message">{{ message() }}</p>
    }
    @if (outcome(); as outcome) {
      <div class="dc-card mt-4 flex flex-col gap-2" tabindex="-1" data-testid="pending-result">
        @if (outcome.trashed > 0) {
          <p class="dc-status">{{ sentText(outcome.trashed) }}</p>
        } @else {
          <p class="dc-warning" i18n>No se ha enviado ningún fichero a la papelera</p>
        }
        @if (outcome.skipped.length > 0) {
          <p i18n>No se han enviado:</p>
          <ul class="list-disc pl-5">
            @for (group of outcome.skipped; track group.reason) {
              <li class="break-words">{{ group.count }} · {{ reasonText(group.reason) }}</li>
            }
          </ul>
        }
        @if (outcome.gone > 0) {
          <p class="dc-hint">{{ goneText(outcome.gone) }}</p>
        }
      </div>
    }
    @if (pending(); as pending) {
      <section class="dc-card mt-4 border-amber-500 dark:border-amber-600" data-testid="pending-notice" aria-labelledby="pending-title">
        <h2 id="pending-title" tabindex="-1" class="text-lg font-semibold" i18n>Borrado pendiente de confirmar</h2>
        <p class="mt-2">{{ countText(pending.fileCount) }}</p>
        <p class="dc-hint">{{ expiresText(pending.expiresAt) }}</p>
        <button dcButton variant="secondary" type="button" class="mt-3" [attr.aria-expanded]="open()" (click)="toggle()" i18n>Revisar los ficheros</button>
        @if (open()) {
          <div class="mt-3 flex flex-col gap-3" data-testid="pending-detail">
            <ul class="max-h-96 overflow-y-auto rounded-md border border-gray-200 p-3 dark:border-gray-800" data-testid="pending-items" tabindex="0" aria-label="Ficheros que se borraron en el Dispositivo" i18n-aria-label>
              @for (item of items(); track item.nodeId) {
                <li class="break-all" tabindex="-1">{{ item.source }} / {{ item.path }}</li>
              }
            </ul>
            @if (pageError()) {
              <p class="dc-alert" role="alert">{{ pageError() }}</p>
            }
            @if (hasMore() && (items().length > 0 || pageError())) {
              <div>
                <button dcButton variant="secondary" type="button" [attr.aria-disabled]="loading() || !online() ? 'true' : null" (click)="more()" i18n>Cargar más</button>
              </div>
            }
            @if (items().length > 0 || !hasMore()) {
              <label class="flex items-start gap-2">
                <input type="checkbox" class="mt-1" [checked]="checked()" (change)="check($event)" />
                <span>{{ acceptText(pending.fileCount) }}</span>
              </label>
              <p class="dc-hint" id="pending-reject-hint" i18n>Rechazar no borra nada en el servidor: los ficheros siguen donde están.</p>
              @if (actionError()) {
                <p class="dc-alert" role="alert">{{ actionError() }}</p>
              }
              <div class="flex flex-wrap gap-3">
                <button dcButton variant="danger" type="button" class="aria-disabled:opacity-60" [attr.aria-disabled]="!checked() || busy() || !online() ? 'true' : null" (click)="confirm()" i18n>Enviar a la papelera</button>
                <button dcButton variant="secondary" type="button" class="aria-disabled:opacity-60" aria-describedby="pending-reject-hint" [attr.aria-disabled]="busy() || !online() ? 'true' : null" (click)="reject()" i18n>Rechazar</button>
              </div>
            }
          </div>
        }
      </section>
    }
  `,
})
export class PendingDeletionSection implements OnInit {
  readonly jobId = input.required<string>();

  private readonly api = inject(BackupApi);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly online = inject(ConnectivityService).online;

  protected readonly pending = signal<PendingDeletion | null>(null);
  protected readonly open = signal(false);
  protected readonly items = signal<readonly PendingDeletionItem[]>([]);
  protected readonly hasMore = signal(true);
  protected readonly checked = signal(false);
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  protected readonly loadError = signal<string | null>(null);
  protected readonly pageError = signal<string | null>(null);
  protected readonly actionError = signal<string | null>(null);
  protected readonly message = signal('');
  protected readonly outcome = signal<Outcome | null>(null);
  /** Changes with the deletion shown: answers about the previous one are dropped. */
  private round = 0;
  /** Changes with each action of the user: a read asked for before it is dropped. */
  private actions = 0;
  private destroyed = false;

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.destroyed = true));
  }

  ngOnInit(): void {
    void this.refresh();
  }

  /** Read again without undoing what the user is doing on the deletion that is still waiting. */
  async reread(): Promise<void> {
    if (this.busy()) return;
    const round = this.round;
    const actions = this.actions;
    try {
      const list = await firstValueFrom(this.api.pendingDeletions(this.jobId()));
      const waiting = list.find((d) => d.state === 'pending') ?? null;
      if (round !== this.round || actions !== this.actions || waiting?.id === this.pending()?.id) return;
      this.loadError.set(null);
      this.show(waiting);
    } catch {
      // What is on screen stays.
    }
  }

  protected countText(count: number): string {
    return pendingCountText(count);
  }

  protected expiresText(at: string): string {
    return expiryText(formatDateTime(at));
  }

  protected acceptText(count: number): string {
    return count === 1
      ? $localize`Entiendo que se enviará 1 fichero a la papelera`
      : $localize`Entiendo que se enviarán ${count}:count: ficheros a la papelera`;
  }

  protected sentText(count: number): string {
    return count === 1 ? $localize`1 enviado a la papelera` : $localize`${count}:count: enviados a la papelera`;
  }

  protected goneText(count: number): string {
    return count === 1
      ? $localize`1 ya no existía o ya estaba en la papelera`
      : $localize`${count}:count: ya no existían o ya estaban en la papelera`;
  }

  protected reasonText(reason: string): string {
    return skippedReasonText(reason);
  }

  protected check(event: Event): void {
    this.checked.set((event.target as HTMLInputElement).checked);
  }

  protected toggle(): void {
    this.open.set(!this.open());
    this.checked.set(false);
    if (this.open() && this.items().length === 0) void this.more();
  }

  protected async more(): Promise<void> {
    const pending = this.pending();
    if (!pending || this.loading() || !this.online()) return;
    const round = this.round;
    const offset = this.items().length;
    const retry = this.pageError() !== null;
    this.loading.set(true);
    this.pageError.set(null);
    try {
      const page = await firstValueFrom(this.api.pendingDeletion(pending.id, offset, PAGE));
      if (round !== this.round) return;
      // It expired or was decided elsewhere since the notice was shown.
      if (page.state !== 'pending') {
        await this.stale($localize`Este borrado ya no está pendiente de aprobación`);
        return;
      }
      this.items.set([...this.items(), ...page.items]);
      const hasMore = page.items.length === PAGE && this.items().length < page.fileCount;
      this.hasMore.set(hasMore);
      // The button goes away with the last page: the focus goes to the first path it brought.
      if (!hasMore && (offset > 0 || retry)) this.focus(`[data-testid="pending-items"] li:nth-child(${offset + 1})`);
    } catch (error) {
      if (round !== this.round) return;
      const api = toApiError(error);
      if (api.status === 404) await this.stale(describeError(api).text);
      else this.pageError.set(describeError(api).text);
    } finally {
      if (round === this.round) this.loading.set(false);
    }
  }

  protected async confirm(): Promise<void> {
    if (!this.checked()) return;
    await this.decide(async (pending) => {
      const result = await firstValueFrom(this.api.confirmPendingDeletion(pending.id));
      this.show(null);
      this.outcome.set(outcomeOf(result, pending.fileCount));
      this.focus('[data-testid="pending-result"]');
    });
  }

  protected async reject(): Promise<void> {
    await this.decide(async (pending) => {
      await firstValueFrom(this.api.rejectPendingDeletion(pending.id));
      this.show(null);
      this.message.set($localize`Borrado rechazado. No se ha borrado nada: los ficheros siguen en el servidor.`);
      this.focus('[data-testid="pending-message"]');
    });
  }

  private async decide(send: (pending: PendingDeletion) => Promise<void>): Promise<void> {
    const pending = this.pending();
    if (!pending || this.busy() || !this.online()) return;
    this.actions++;
    this.busy.set(true);
    this.actionError.set(null);
    this.message.set('');
    this.outcome.set(null);
    try {
      await send(pending);
      await this.refresh();
    } catch (error) {
      const api = toApiError(error);
      if (api.code === 'pending_deletion_not_pending' || api.status === 404) await this.stale(describeError(api).text);
      else this.actionError.set(describeError(api).text);
    } finally {
      this.busy.set(false);
    }
  }

  /** The deletion shown can no longer be decided: it says so and loads the one waiting now, if any. */
  private async stale(message: string): Promise<void> {
    this.show(null);
    this.message.set(message);
    this.focus('[data-testid="pending-message"]');
    await this.refresh();
    if (this.pending()) this.focus('#pending-title');
  }

  private async refresh(): Promise<void> {
    this.loadError.set(null);
    try {
      const list = await firstValueFrom(this.api.pendingDeletions(this.jobId()));
      this.show(list.find((d) => d.state === 'pending') ?? null);
    } catch (error) {
      this.loadError.set($localize`No se pudo consultar si hay borrados pendientes\: ${describeError(toApiError(error)).text}:reason:`);
    }
  }

  /** Changing the deletion shown starts from scratch: the box is never carried over. */
  private show(pending: PendingDeletion | null): void {
    this.round++;
    this.pending.set(pending);
    this.open.set(false);
    this.items.set([]);
    this.hasMore.set(true);
    this.checked.set(false);
    this.loading.set(false);
    this.pageError.set(null);
    this.actionError.set(null);
  }

  private focus(selector: string): void {
    if (this.destroyed) return;
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus(), { injector: this.injector });
  }
}

function outcomeOf({ trashed, skipped }: ConfirmResult, fileCount: number): Outcome {
  const counts = new Map<string, number>();
  for (const { reason } of skipped) counts.set(reason, (counts.get(reason) ?? 0) + 1);
  return {
    trashed,
    skipped: [...counts].map(([reason, count]) => ({ reason, count })),
    gone: Math.max(0, fileCount - trashed - skipped.length),
  };
}
