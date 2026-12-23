import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, OnInit, afterNextRender, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable, Subject, catchError, firstValueFrom, map, mergeMap, of } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { ActiveReservation, QuotaApi, UserStorage } from '../../../shared/api/quota-api';
import { SpaceApi, SpaceDetail } from '../../../shared/api/space-api';
import { UserAdminApi, UserSummary } from '../../../shared/api/user-admin-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { FormError } from '../../../shared/ui/form-error';
import { QuotaDialog, QuotaDialogData } from './quota-dialog';
import { QuotaUsage } from './quota-usage-bar';
import { ReservationsSection } from './reservations-section';

type Tab = 'spaces' | 'users';

interface StorageState {
  readonly storage?: UserStorage;
  readonly error?: UserMessage;
}

/** How many `GET …/storage` run at once: with many users the server is not asked for all of them together. */
const STORAGE_CONCURRENCY = 4;

/** `/admin/quotas` (issue 0165): quotas of Spaces and users and, for the superadmin, the Runs that hold quota. */
@Component({
  selector: 'app-quotas-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormError, QuotaUsage, ReservationsSection],
  template: `
    <h1 i18n>Cuotas</h1>
    <div class="mt-4 flex gap-2" role="tablist" aria-label="Apartados" i18n-aria-label (keydown)="switchTab($event)">
      @for (t of tabs; track t.id) {
        <button
          type="button"
          role="tab"
          class="dc-button"
          [class.dc-button-primary]="tab() === t.id"
          [class.dc-button-secondary]="tab() !== t.id"
          [id]="'quotas-tab-' + t.id"
          [attr.aria-selected]="tab() === t.id"
          [attr.tabindex]="tab() === t.id ? 0 : -1"
          (click)="show(t.id)"
        >
          {{ t.label }}
        </button>
      }
    </div>

    <div class="mt-4" role="tabpanel" [attr.aria-labelledby]="'quotas-tab-' + tab()">
      @if (tab() === 'spaces') {
        <div class="empty:hidden"><app-form-error [message]="spacesError()" /></div>
        @if (spaces(); as spaces) {
          <ul class="grid gap-4">
            @for (space of spaces; track space.id) {
              <li class="dc-card" data-testid="quota-row">
                <h2 class="break-all">{{ space.name }}</h2>
                <app-quota-usage
                  [name]="space.name"
                  [usedBytes]="space.usage.usedBytes"
                  [reservedBytes]="space.usage.reservedBytes"
                  [quotaBytes]="space.usage.quotaBytes"
                />
                <button i18n type="button" class="dc-button dc-button-secondary mt-3" (click)="editSpace(space)">Cambiar la cuota</button>
              </li>
            } @empty {
              <li i18n>No hay Espacios que puedas gestionar.</li>
            }
          </ul>
        }
        @if (superadmin()) {
          <app-reservations-section scope="space" [options]="spaces() ?? []" (changed)="refreshAfter($event)" />
        }
      } @else {
        <div class="empty:hidden"><app-form-error [message]="usersError()" /></div>
        @if (users(); as users) {
          <ul class="grid gap-4">
            @for (user of users; track user.id) {
              <li class="dc-card" data-testid="quota-row" [attr.data-user]="user.id">
                <h2 class="break-all" tabindex="-1">{{ title(user) }}</h2>
                @let state = storages()[user.id];
                @if (state?.storage; as storage) {
                  <app-quota-usage
                    [name]="title(user)"
                    [usedBytes]="storage.usedBytes"
                    [reservedBytes]="storage.reservedBytes"
                    [quotaBytes]="storage.quotaBytes"
                  />
                  <button i18n type="button" class="dc-button dc-button-secondary mt-3" (click)="editUser(user, storage)">Cambiar la cuota</button>
                }
                @if (state?.error; as message) {
                  <div class="mt-2"><app-form-error [message]="message" /></div>
                  <button i18n type="button" class="dc-button dc-button-secondary mt-3" (click)="retry(user.id)">Reintentar</button>
                }
                @if (!state) {
                  <p i18n class="mt-2">Cargando…</p>
                }
              </li>
            } @empty {
              <li i18n>No hay usuarios que puedas gestionar.</li>
            }
          </ul>
        }
        @if (superadmin()) {
          <app-reservations-section scope="user" [options]="userOptions()" (changed)="refreshAfter($event)" />
        }
      }
    </div>
  `,
})
export class QuotasPage implements OnInit {
  private readonly spaceApi = inject(SpaceApi);
  private readonly userApi = inject(UserAdminApi);
  private readonly quotaApi = inject(QuotaApi);
  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly tabs: readonly { id: Tab; label: string }[] = [
    { id: 'spaces', label: $localize`Espacios` },
    { id: 'users', label: $localize`Usuarios` },
  ];
  protected readonly tab = signal<Tab>('spaces');
  protected readonly superadmin = computed(() => this.auth.user()?.role === 'superadmin');

  protected readonly spaces = signal<readonly SpaceDetail[] | null>(null);
  protected readonly spacesError = signal<UserMessage | null>(null);
  protected readonly users = signal<readonly UserSummary[] | null>(null);
  protected readonly usersError = signal<UserMessage | null>(null);
  protected readonly storages = signal<Readonly<Record<string, StorageState>>>({});
  protected readonly userOptions = computed(() => (this.users() ?? []).map((user) => ({ id: user.id, name: this.title(user) })));

  private readonly queue = new Subject<string>();
  private usersRequested = false;

  constructor() {
    this.queue
      .pipe(
        mergeMap((id) => this.readStorage(id), STORAGE_CONCURRENCY),
        takeUntilDestroyed(),
      )
      .subscribe(([id, state]) => this.keep(id, state));
  }

  ngOnInit(): void {
    void this.loadSpaces();
  }

  protected title(user: UserSummary): string {
    return `${user.displayName} (${user.userName})`;
  }

  protected show(tab: Tab): void {
    this.tab.set(tab);
    if (tab === 'users') void this.loadUsers();
    else void this.loadSpaces();
  }

  protected switchTab(event: KeyboardEvent): void {
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
    event.preventDefault();
    const next: Tab = this.tab() === 'spaces' ? 'users' : 'spaces';
    this.show(next);
    this.focus(`#quotas-tab-${next}`);
  }

  protected editSpace(space: SpaceDetail): Promise<void> {
    return this.edit(
      {
        title: $localize`Cuota de ${space.name}:name:`,
        hint: $localize`Sin cuota, el Espacio no tiene límite. 1 GB son 1024 MB.`,
        quotaBytes: space.usage.quotaBytes,
        save: (bytes) => this.spaceApi.setQuota(space.id, bytes),
      },
      () => this.loadSpaces(),
    );
  }

  protected editUser(user: UserSummary, storage: UserStorage): Promise<void> {
    return this.edit(
      {
        title: $localize`Cuota de ${this.title(user)}:name:`,
        hint: $localize`Sin cuota, el usuario no tiene límite. 1 GB son 1024 MB.`,
        quotaBytes: storage.quotaBytes,
        save: (bytes) => this.quotaApi.setUserQuota(user.id, bytes),
      },
      () => this.queue.next(user.id),
    );
  }

  protected retry(id: string): void {
    // The error and its button stay until the answer, so the focus is not lost.
    this.readStorage(id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(([, state]) => {
        this.keep(id, state);
        if (state.storage) this.focus(`[data-user="${id}"] h2`);
      });
  }

  protected refreshAfter(run: ActiveReservation): void {
    if (this.tab() === 'spaces') void this.loadSpaces();
    else if (this.storages()[run.userId]) this.queue.next(run.userId);
  }

  /** A failed reread keeps the figures: the row, and the button that has the focus, stay where they were. */
  private keep(id: string, state: StorageState): void {
    this.storages.update((all) => ({ ...all, [id]: state.storage ? state : { ...all[id], error: state.error } }));
  }

  private async edit(data: QuotaDialogData, reload: () => unknown): Promise<void> {
    const saved = await this.dialogs.open<boolean, QuotaDialogData>(QuotaDialog, { data, labelledBy: 'quota-dialog-title' });
    if (saved) await reload();
  }

  private readStorage(id: string): Observable<[string, StorageState]> {
    return this.quotaApi.userStorage(id).pipe(
      map((storage): [string, StorageState] => [id, { storage }]),
      catchError((error: unknown) => of<[string, StorageState]>([id, { error: describeError(toApiError(error)) }])),
    );
  }

  private async loadSpaces(): Promise<void> {
    try {
      this.spaces.set(await firstValueFrom(this.spaceApi.listManaged(null)));
      this.spacesError.set(null);
    } catch (error) {
      this.spacesError.set(describeError(toApiError(error)));
    }
  }

  private async loadUsers(): Promise<void> {
    if (this.usersRequested) return;
    this.usersRequested = true;
    try {
      const users = await firstValueFrom(this.userApi.list());
      this.usersError.set(null);
      this.users.set(users);
      for (const user of users) this.queue.next(user.id);
    } catch (error) {
      this.usersRequested = false;
      this.usersError.set(describeError(toApiError(error)));
    }
  }

  private focus(selector: string): void {
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus(), { injector: this.injector });
  }
}
