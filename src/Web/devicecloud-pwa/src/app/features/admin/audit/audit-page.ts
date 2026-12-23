import { ListRange } from '@angular/cdk/collections';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import {
  AUDIT_OUTCOMES,
  AUDIT_PRINCIPAL_TYPES,
  AuditApi,
  AuditEntry,
  AuditFilters,
} from '../../../shared/api/audit-api';
import { SpaceApi, SpaceDetail } from '../../../shared/api/space-api';
import { UserAdminApi, UserSummary } from '../../../shared/api/user-admin-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { Button } from '../../../shared/ui/button';
import { FormError } from '../../../shared/ui/form-error';
import { DateTimePipe, formatDateTime } from '../../../shared/ui/format';
import { VirtualList, VirtualListItem } from '../../../shared/ui/virtual-list';
import { AuditEntryDialog, AuditEntryView } from './audit-entry-dialog';
import { auditRequest, filterParams, filtersFromParams } from './audit-filters';
import { detailPairs, outcomeLabel, principalText, principalTypeLabel } from './audit-format';

/** Rows left below the visible ones when the next page is asked for. */
const PAGE_MARGIN = 10;

/**
 * `/admin/audit` (issue 0166): the audit log, newest first, with its filters kept in the URL. The server limits an admin
 * to their scope.
 */
@Component({
  selector: 'app-audit-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, Button, FormError, DateTimePipe, VirtualList, VirtualListItem],
  template: `
    <p><a i18n routerLink="/admin">Volver a Administración</a></p>
    <h1 i18n class="mt-2">Auditoría</h1>

    <form class="dc-card mt-6 flex flex-wrap items-end gap-4" [formGroup]="form" (ngSubmit)="apply()" novalidate i18n-aria-label aria-label="Filtros">
      <div class="dc-field">
        <label i18n class="dc-label" for="audit-from">Desde</label>
        <input class="dc-input" id="audit-from" type="date" formControlName="from" />
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="audit-to">Hasta</label>
        <input class="dc-input" id="audit-to" type="date" formControlName="to" />
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="audit-action">Acción</label>
        <input class="dc-input" id="audit-action" type="text" formControlName="action" autocomplete="off" maxlength="128" aria-describedby="audit-action-hint" />
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="audit-outcome">Resultado</label>
        <select class="dc-input" id="audit-outcome" formControlName="outcome">
          <option i18n value="">Cualquiera</option>
          @for (outcome of outcomes; track outcome) {
            <option [value]="outcome">{{ outcomeLabel(outcome) }}</option>
          }
        </select>
      </div>
      <div class="dc-field min-w-0 max-w-full">
        <label i18n class="dc-label" for="audit-person">Persona</label>
        <select class="dc-input" id="audit-person" formControlName="person" (change)="pickPerson()">
          <option i18n value="">Cualquiera</option>
          @for (user of people(); track user.id) {
            <option [value]="user.id">{{ label(user) }}</option>
          }
        </select>
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="audit-principal-type">Tipo de principal</label>
        <select class="dc-input" id="audit-principal-type" formControlName="principalType">
          <option i18n value="">Cualquiera</option>
          @for (type of principalTypes; track type) {
            <option [value]="type">{{ principalTypeLabel(type) }}</option>
          }
        </select>
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="audit-principal">Id del principal</label>
        <input class="dc-input" id="audit-principal" type="text" formControlName="principalId" autocomplete="off" />
      </div>
      <div class="dc-field min-w-0 max-w-full">
        <label i18n class="dc-label" for="audit-space">Espacio</label>
        <select class="dc-input" id="audit-space" formControlName="spaceId">
          <option i18n value="">Cualquiera</option>
          @for (space of spaceOptions(); track space.id) {
            <option [value]="space.id">{{ space.name }}</option>
          }
        </select>
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="audit-node">Id del Nodo</label>
        <input class="dc-input" id="audit-node" type="text" formControlName="nodeId" autocomplete="off" />
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="audit-target">Id del objetivo</label>
        <input class="dc-input" id="audit-target" type="text" formControlName="targetId" autocomplete="off" />
      </div>
      @if (superadmin()) {
        <div class="dc-field min-w-0 max-w-full">
          <label i18n class="dc-label" for="audit-created-by">Cuenta creada por</label>
          <select class="dc-input" id="audit-created-by" formControlName="targetCreatedBy" aria-describedby="audit-created-by-hint">
            <option i18n value="">Cualquiera</option>
            @for (creator of creatorOptions(); track creator.id) {
              <option [value]="creator.id">{{ creator.name }}</option>
            }
          </select>
        </div>
      }
      <button i18n dcButton type="submit">Filtrar</button>
      <a i18n class="dc-touch inline-flex items-center" routerLink="/admin/audit">Quitar filtros</a>
      <p i18n class="dc-hint w-full" id="audit-action-hint">Acción: el nombre exacto o un prefijo terminado en «.*», por ejemplo «storage.*».</p>
      @if (superadmin()) {
        <p i18n class="dc-hint w-full" id="audit-created-by-hint">«Cuenta creada por» muestra las entradas cuyo objetivo es una cuenta que creó esa persona.</p>
      }
      <div class="w-full empty:hidden"><app-form-error [message]="queryError()" /></div>
    </form>

    @if (namesFailed()) {
      <p i18n class="dc-hint mt-4">No se han podido cargar los nombres: se muestran los identificadores.</p>
    }

    <p #statusLine class="mt-4" role="status" tabindex="-1" data-testid="audit-status">{{ status() }}</p>

    <div class="mt-2 empty:hidden">
      <app-form-error [message]="error()" />
    </div>
    @if (error()) {
      <button i18n dcButton variant="secondary" type="button" class="mt-2" (click)="retry()" [attr.aria-disabled]="loading()">Reintentar</button>
    }

    @if (entries().length > 0) {
      <dc-virtual-list
        class="mt-2"
        i18n-label
        label="Entradas de auditoría"
        [items]="entries()"
        [more]="nextCursor() !== null"
        [key]="entryKey"
        [itemSize]="84"
        [maxHeight]="maxHeight"
        (rangeChange)="range.set($event)"
      >
        <ng-template dcVirtualListItem let-entry>
          <button type="button" data-testid="audit-row" class="flex h-full w-full min-w-0 flex-col justify-center border-b border-gray-300 px-2 text-left focus-visible:-outline-offset-2 dark:border-gray-700" (click)="open(entry)">
            <span class="flex w-full gap-3">
              <time [attr.datetime]="entry.at">{{ entry.at | dcDate }}</time>
              <span>{{ outcomeLabel(entry.outcome) }}</span>
              @if (entry.repeatCount > 1) {
                <span>×{{ entry.repeatCount }}</span>
              }
            </span>
            <span class="w-full truncate font-medium" data-testid="audit-row-action">{{ entry.action }}</span>
            <span class="dc-hint w-full truncate" data-testid="audit-row-principal">{{ who(entry) }}</span>
          </button>
        </ng-template>
      </dc-virtual-list>
    }
  `,
})
export class AuditPage {
  private readonly api = inject(AuditApi);
  private readonly userApi = inject(UserAdminApi);
  private readonly spaceApi = inject(SpaceApi);
  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyed = inject(DestroyRef);

  protected readonly outcomes = AUDIT_OUTCOMES;
  protected readonly principalTypes = AUDIT_PRINCIPAL_TYPES;
  protected readonly outcomeLabel = outcomeLabel;
  protected readonly principalTypeLabel = principalTypeLabel;
  protected readonly maxHeight = Math.max(336, window.innerHeight - 340);

  protected readonly form = inject(NonNullableFormBuilder).group({
    from: '',
    to: '',
    action: '',
    outcome: '',
    person: '',
    principalType: '',
    principalId: '',
    spaceId: '',
    nodeId: '',
    targetId: '',
    targetCreatedBy: '',
  });

  protected readonly superadmin = computed(() => this.auth.user()?.role === 'superadmin');
  protected readonly entryKey = (entry: AuditEntry) => entry.id;
  protected readonly entries = signal<readonly AuditEntry[]>([]);
  protected readonly loading = signal(false);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly queryError = signal<UserMessage | null>(null);
  protected readonly namesFailed = signal(false);
  protected readonly range = signal<ListRange>({ start: 0, end: 0 });
  protected readonly nextCursor = signal<string | null>(null);
  private readonly filters = signal<AuditFilters>({});
  private readonly users = signal<readonly UserSummary[]>([]);
  private readonly spaces = signal<readonly SpaceDetail[]>([]);
  private readonly statusLine = viewChild.required<ElementRef<HTMLElement>>('statusLine');
  private request?: Subscription;
  private restarted = false;

  protected readonly people = computed(() => [...this.users()].sort((a, b) => this.label(a).localeCompare(this.label(b))));
  /** A filter of the URL that is not among the names (a deleted Space or account) keeps its own option. */
  protected readonly spaceOptions = computed(() => withRaw(this.spaces(), this.filters().spaceId));
  protected readonly creatorOptions = computed(() =>
    withRaw(
      this.people()
        .filter((user) => user.role !== 'user')
        .map((user) => ({ id: user.id, name: this.label(user) })),
      this.filters().targetCreatedBy,
    ),
  );

  protected readonly status = computed(() => {
    if (this.error() || this.queryError()) return '';
    const count = this.entries().length;
    if (count === 0) {
      return this.loading() || this.nextCursor() !== null ? $localize`Cargando…` : $localize`No hay entradas que coincidan con los filtros.`;
    }
    if (this.nextCursor() !== null) return $localize`Al menos ${count}:count: entradas`;
    return count === 1 ? $localize`1 entrada` : $localize`${count}:count: entradas`;
  });

  constructor() {
    this.userApi
      .list()
      .pipe(takeUntilDestroyed())
      .subscribe({ next: (users) => this.users.set(users), error: () => this.namesFailed.set(true) });
    this.spaceApi
      .listManaged(null)
      .pipe(takeUntilDestroyed())
      .subscribe({ next: (spaces) => this.spaces.set(spaces), error: () => this.namesFailed.set(true) });
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      const filters = filtersFromParams(params);
      this.filters.set(filters);
      this.form.reset({ ...filters, person: filters.principalId ?? '' });
      this.restart();
    });
    this.destroyed.onDestroy(() => this.request?.unsubscribe());
    effect(() => {
      const cursor = this.nextCursor();
      if (cursor === null || this.loading() || this.error()) return;
      if (this.range().end >= this.entries().length - PAGE_MARGIN) untracked(() => this.load(cursor));
    });
  }

  protected label(user: UserSummary): string {
    return `${user.displayName} (${user.userName})`;
  }

  /** A login is anonymous: the account it is about is what tells whose it was. */
  protected who(entry: AuditEntry): string {
    const principal = principalText(entry.principal, (id) => this.userName(id));
    const about = entry.principal.type === 'Anonymous' && entry.targetId ? this.userName(entry.targetId) : null;
    return about ? $localize`${principal}:principal: · sobre ${about}:target:` : principal;
  }

  protected pickPerson(): void {
    this.form.controls.principalId.setValue(this.form.controls.person.value);
  }

  /** The URL is the source of the filters; asking again for the same ones queries again. */
  protected apply(): void {
    const { person: _person, ...values } = this.form.getRawValue();
    const next = filterParams(values);
    if (JSON.stringify(next) === JSON.stringify(filterParams(this.filters()))) this.restart();
    else void this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }

  protected retry(): void {
    if (!this.loading()) this.load(this.nextCursor(), true);
  }

  protected open(entry: AuditEntry): void {
    this.dialogs.open<void, AuditEntryView>(AuditEntryDialog, { data: this.view(entry), labelledBy: 'audit-entry-title' });
  }

  private restart(): void {
    this.range.set({ start: 0, end: 0 });
    this.request?.unsubscribe();
    this.entries.set([]);
    this.nextCursor.set(null);
    this.error.set(null);
    this.queryError.set(null);
    this.load(null);
  }

  /** One request at a time, always with the current filters: a new filter cancels it. */
  private load(cursor: string | null, retrying = false): void {
    this.request?.unsubscribe();
    this.loading.set(true);
    this.request = this.api.list(auditRequest(this.filters(), this.superadmin()), cursor).subscribe({
      next: (page) => {
        // Moved before the retry button goes away, so the focus does not fall to the page.
        if (retrying) this.statusLine().nativeElement.focus();
        const known = new Set(this.entries().map((entry) => entry.id));
        this.entries.update((entries) => [...entries, ...page.items.filter((entry) => !known.has(entry.id))]);
        this.nextCursor.set(page.nextCursor);
        this.error.set(null);
        this.restarted = false;
        this.loading.set(false);
      },
      error: (failure: unknown) => {
        const apiError = toApiError(failure);
        this.loading.set(false);
        if (apiError.code === 'invalid_cursor' && cursor !== null && !this.restarted) {
          this.restarted = true;
          this.restart();
        } else if (apiError.code === 'invalid_audit_query') {
          this.nextCursor.set(null);
          this.queryError.set(describeError(apiError));
        } else {
          this.error.set(describeError(apiError));
        }
      },
    });
  }

  private userName(id: string): string | null {
    const user = this.users().find((candidate) => candidate.id === id);
    return user ? this.label(user) : null;
  }

  private view(entry: AuditEntry): AuditEntryView {
    const space = this.spaces().find((candidate) => candidate.id === entry.spaceId);
    const target = entry.targetId ? this.userName(entry.targetId) : null;
    const fields: [string, string | null][] = [
      [$localize`Fecha`, formatDateTime(entry.at)],
      [$localize`Última vez`, entry.repeatCount > 1 && entry.lastAt ? formatDateTime(entry.lastAt) : null],
      [$localize`Repeticiones`, String(entry.repeatCount)],
      [$localize`Principal`, this.who(entry)],
      [$localize`Acción`, entry.action],
      [$localize`Resultado`, outcomeLabel(entry.outcome)],
      [$localize`Nodo`, entry.nodeId],
      [$localize`Espacio`, space ? `${space.name} (${space.id})` : entry.spaceId],
      [$localize`Objetivo`, target ? `${target} (${entry.targetId})` : entry.targetId],
      [$localize`Dirección de origen`, entry.sourceAddress],
    ];
    return {
      fields: fields.filter((field): field is [string, string] => field[1] !== null),
      details: detailPairs(entry.details),
    };
  }
}

function withRaw<T extends { readonly id: string; readonly name: string }>(options: readonly T[], selected: string | undefined) {
  if (!selected || options.some((option) => option.id === selected)) return options;
  return [...options, { id: selected, name: selected }];
}
