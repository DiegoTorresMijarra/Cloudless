import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ApprovalCounter } from '../../core/approvals/approval-counter';
import { AuthService } from '../../core/auth/auth.service';
import { toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { ApprovalListItem, ApprovalScope, ApprovalStatus, ApprovalsApi } from '../../shared/api/approvals-api';
import { formatDateTime } from '../../shared/ui/format';
import { FormError } from '../../shared/ui/form-error';
import { onRevisit } from '../../shared/ui/revisit';
import { STATUS_LABELS, clean, requesterKind } from './approval-labels';

/** `/approvals` (issue 0292): the own requests, pending ones first; the superadmin can also see all of them. */
@Component({
  selector: 'app-approvals-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, FormError],
  template: `
    <h1 i18n>Aprobaciones</h1>
    @if (isSuperadmin()) {
      <div class="mt-3 flex gap-2">
        <button i18n type="button" class="dc-button dc-button-secondary" data-testid="scope-mine" [attr.aria-pressed]="scope() === 'mine'" (click)="setScope('mine')">Las mías</button>
        <button i18n type="button" class="dc-button dc-button-secondary" data-testid="scope-all" [attr.aria-pressed]="scope() === 'all'" (click)="setScope('all')">Todas</button>
      </div>
    }
    <div class="dc-field mt-3">
      <label i18n class="dc-label" for="approval-status">Estado</label>
      <select class="dc-input" id="approval-status" (change)="setStatus($event)">
        <option i18n value="" [selected]="status() === ''">Cualquiera</option>
        @for (option of statuses; track option[0]) {
          <option [value]="option[0]" [selected]="status() === option[0]">{{ option[1] }}</option>
        }
      </select>
    </div>
    @if (rejections(); as count) {
      <p i18n class="dc-warning mt-3" data-testid="superadmin-rejections">{count, plural, =1 {El superadmin rechazó 1 solicitud de tus IA} other {El superadmin rechazó {{ count }} solicitudes de tus IA}}</p>
    }
    <app-form-error [message]="error()" />
    @if (failed() && !loading()) {
      <button i18n type="button" class="dc-button dc-button-secondary mt-2" (click)="retry()">Reintentar</button>
    }
    <ul class="mt-3">
      @for (item of ordered(); track item.id) {
        <li class="dc-card mt-2" data-testid="approval-row">
          <a class="break-words" [routerLink]="['/approvals', item.id]">{{ text(item.summary, 500) }}</a>
          <p class="mt-1">
            <span class="dc-badge">{{ label(item.status) }}</span>
            @if (item.rejectedBySuperadmin) {
              <span i18n class="dc-badge ms-2">Rechazada por el superadmin</span>
            }
            <span i18n class="ms-2 break-words">Lo pide {{ text(item.requester.label) }} ({{ kind(item.requester.kind) }})</span>
          </p>
          @if (scope() === 'all' && item.owner) {
            <p i18n class="break-words">Dueño: {{ text(item.owner.userName) }}</p>
          }
          @if (item.status === 'pending') {
            <p i18n class="dc-hint">Caduca el {{ date(item.expiresAt) }}</p>
          }
        </li>
      }
    </ul>
    @if (loading()) {
      <p i18n role="status">Cargando…</p>
    } @else if (!error() && !items().length) {
      <p i18n class="mt-3">No hay solicitudes. Cuando una IA o un Token pida algo que necesita tu permiso, aparecerá aquí.</p>
    }
    @if (nextCursor() && !loading() && !failed()) {
      <button i18n type="button" class="dc-button dc-button-secondary mt-3" (click)="more()">Cargar más</button>
    }
  `,
})
export class ApprovalsPage {
  private readonly api = inject(ApprovalsApi);
  private readonly auth = inject(AuthService);
  private request: Subscription | null = null;
  protected readonly rejections = inject(ApprovalCounter).rejectedBySuperadmin;

  protected readonly statuses = Object.entries(STATUS_LABELS);
  protected readonly isSuperadmin = computed(() => this.auth.user()?.role === 'superadmin');
  protected readonly scope = signal<ApprovalScope>('mine');
  protected readonly status = signal<ApprovalStatus | ''>('');
  protected readonly items = signal<readonly ApprovalListItem[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly failed = signal<Load | null>(null);
  private pages = 0;
  protected readonly ordered = computed(() => [...this.items()].sort((a, b) => Number(b.status === 'pending') - Number(a.status === 'pending')));
  protected readonly text = clean;
  protected readonly kind = requesterKind;
  protected readonly date = formatDateTime;

  constructor() {
    const userId = computed(() => this.auth.user()?.id ?? null);
    effect(() => {
      const id = userId();
      untracked(() => {
        this.scope.set('mine');
        this.status.set('');
        this.items.set([]);
        if (id !== null) this.load('fresh');
        else this.request?.unsubscribe();
      });
    });
    onRevisit(() => this.load('refresh'));
  }

  protected label(status: ApprovalStatus): string {
    return STATUS_LABELS[status] ?? clean(status, 40);
  }

  protected setScope(scope: ApprovalScope): void {
    this.scope.set(scope);
    this.load('fresh');
  }

  protected setStatus(event: Event): void {
    this.status.set((event.target as HTMLSelectElement).value as ApprovalStatus | '');
    this.load('fresh');
  }

  protected more(): void {
    this.load('more');
  }

  protected retry(): void {
    this.load(this.failed() ?? 'fresh');
  }

  /** The request under way is dropped: its answer belongs to another filter, account or moment. */
  private load(mode: Load): void {
    this.request?.unsubscribe();
    this.loading.set(true);
    this.error.set(null);
    this.failed.set(null);
    if (mode === 'fresh') {
      this.items.set([]);
      this.nextCursor.set(null);
      this.pages = 0;
    }
    const cursor = mode === 'more' ? (this.nextCursor() ?? undefined) : undefined;
    this.request = this.api.list({ scope: this.scope(), status: this.status() || undefined, cursor }).subscribe({
      next: (page) => {
        this.loading.set(false);
        // Coming back rereads the first page only: what was loaded after it stays, and so does where it ended.
        if (mode === 'refresh' && this.pages > 1) {
          const fresh = new Set(page.items.map((item) => item.id));
          this.items.update((items) => [...page.items, ...items.filter((item) => !fresh.has(item.id))]);
          return;
        }
        this.items.update((items) => (mode === 'more' ? [...items, ...page.items] : page.items));
        this.pages = mode === 'more' ? this.pages + 1 : 1;
        this.nextCursor.set(page.nextCursor);
      },
      error: (error) => {
        const apiError = toApiError(error);
        if (mode === 'more' && apiError.code === 'invalid_cursor') return this.load('fresh');
        this.loading.set(false);
        this.error.set(describeError(apiError));
        this.failed.set(mode);
      },
    });
  }
}

type Load = 'fresh' | 'more' | 'refresh';
