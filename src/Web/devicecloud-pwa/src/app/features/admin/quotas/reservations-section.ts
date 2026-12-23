import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, OnInit, afterNextRender, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { ActiveReservation, ActiveReservations, QuotaApi } from '../../../shared/api/quota-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { FormError } from '../../../shared/ui/form-error';
import { BytesPipe, DateTimePipe } from '../../../shared/ui/format';
import { CancelRunDialog } from './cancel-run-dialog';

/** «Ejecuciones que retienen cuota» (superadmin only, issue 0165): of everything or of one Space or user. */
@Component({
  selector: 'app-reservations-section',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormError, BytesPipe, DateTimePipe],
  template: `
    <section class="dc-card mt-6" data-testid="reservations" aria-labelledby="reservations-title">
      <h2 i18n id="reservations-title" tabindex="-1">Ejecuciones que retienen cuota</h2>
      <div class="dc-field mt-4 min-w-0 max-w-full">
        @if (scope() === 'space') {
          <label i18n class="dc-label" for="reservations-space">Espacio</label>
        } @else {
          <label i18n class="dc-label" for="reservations-user">Usuario</label>
        }
        <select class="dc-input" [id]="'reservations-' + scope()" (change)="choose($event)">
          <option i18n value="">Sin filtrar</option>
          @for (option of options(); track option.id) {
            <option [value]="option.id">{{ option.name }}</option>
          }
        </select>
      </div>
      <div class="mt-3 empty:hidden" role="status">{{ status() }}</div>
      <div class="mt-3 empty:hidden"><app-form-error [message]="failure()" /></div>
      <div class="mt-3 empty:hidden"><app-form-error [message]="loadError()" /></div>
      @if (reservations(); as data) {
        @if (data.items.length === 0) {
          <p i18n class="mt-3">Ninguna Ejecución retiene cuota.</p>
        } @else {
          <p i18n class="mt-3 font-medium">Total retenido: {{ data.totals.remainingBytes | dcBytes }}</p>
          <ul class="mt-3 grid gap-3">
            @for (item of data.items; track item.runId) {
              <li class="dc-card" data-testid="reservation">
                @if (item.runState === 'orphan') {
                  <p i18n class="font-medium">Reserva sin Ejecución en «{{ item.spaceName }}»</p>
                  <p i18n>Retiene {{ item.remainingBytes | dcBytes }}. Caduca el {{ item.expiresAt | dcDate }}.</p>
                } @else {
                  <p class="break-all font-medium">{{ item.deviceName }} · {{ item.jobName }}</p>
                  <p i18n class="break-all">{{ item.userName }} en «{{ item.spaceName }}»</p>
                  <p i18n>Retiene {{ item.remainingBytes | dcBytes }}.</p>
                  @if (item.lastActivityAt) {
                    <p i18n class="dc-hint">Última actividad: {{ item.lastActivityAt | dcDate }}</p>
                  }
                  <button i18n type="button" class="dc-button dc-button-secondary mt-2" [attr.aria-disabled]="busy()" (click)="cancel(item)">Cancelar Ejecución</button>
                }
              </li>
            }
          </ul>
        }
      }
    </section>
  `,
})
export class ReservationsSection implements OnInit {
  readonly scope = input.required<'space' | 'user'>();
  readonly options = input.required<readonly { readonly id: string; readonly name: string }[]>();
  /** A Run was cancelled or had already ended: the figures of its Space and user changed. */
  readonly changed = output<ActiveReservation>();

  private readonly api = inject(QuotaApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  protected readonly reservations = signal<ActiveReservations | null>(null);
  protected readonly loadError = signal<UserMessage | null>(null);
  protected readonly failure = signal<UserMessage | null>(null);
  protected readonly status = signal('');
  protected readonly busy = signal(false);
  private chosen = '';
  private request = 0;
  private destroyed = false;

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.destroyed = true));
  }

  ngOnInit(): void {
    void this.load();
  }

  protected choose(event: Event): void {
    this.chosen = (event.target as HTMLSelectElement).value;
    this.status.set('');
    this.failure.set(null);
    this.reservations.set(null);
    void this.load();
  }

  protected async cancel(item: ActiveReservation): Promise<void> {
    if (this.busy()) return;
    const accepted = await this.dialogs.open<boolean, ActiveReservation>(CancelRunDialog, { data: item, labelledBy: 'cancel-run-title', role: 'alertdialog' });
    if (!accepted) return;
    this.busy.set(true);
    this.status.set('');
    this.failure.set(null);
    try {
      await firstValueFrom(this.api.cancelRun(item.runId), { defaultValue: undefined });
      this.status.set($localize`Ejecución cancelada`);
    } catch (error) {
      this.failure.set(describeError(toApiError(error)));
    }
    // The tab may have changed meanwhile: the other one reads its own figures.
    if (this.destroyed) return;
    // Also after an error: a Run that had already ended must leave the list.
    this.changed.emit(item);
    await this.load();
    this.busy.set(false);
    // The button that asked may be gone with its Run.
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>('#reservations-title')?.focus(), { injector: this.injector });
  }

  private async load(): Promise<void> {
    const request = ++this.request;
    const filter = this.chosen === '' ? null : this.scope() === 'space' ? { spaceId: this.chosen } : { userId: this.chosen };
    try {
      const data = await firstValueFrom(this.api.activeReservations(filter));
      if (request !== this.request) return;
      this.reservations.set(data);
      this.loadError.set(null);
    } catch (error) {
      if (request !== this.request) return;
      this.loadError.set(describeError(toApiError(error)));
    }
  }
}
