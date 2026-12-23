import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { Role } from '../../../shared/api/identity-api';
import { UserAdminApi, UserStatus, UserSummary } from '../../../shared/api/user-admin-api';
import { FormError } from '../../../shared/ui/form-error';
import { ROLE_LABELS, STATUS_LABELS } from './user-admin-rules';

/** `/admin/users`: users of the installation with filters by role, status and text (issue 0036). */
@Component({
  selector: 'app-users-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, FormError],
  template: `
    <div class="flex flex-wrap items-center justify-between gap-4">
      <h1 i18n>Usuarios</h1>
      <a i18n routerLink="/admin/users/new" class="dc-button dc-button-primary no-underline">Nuevo usuario</a>
    </div>

    <form class="dc-card mt-6 flex flex-wrap items-end gap-4" [formGroup]="filter" (ngSubmit)="load()" role="search" i18n-aria-label aria-label="Filtrar usuarios">
      <div class="dc-field">
        <label i18n class="dc-label" for="users-filter-role">Rol</label>
        <select class="dc-input" id="users-filter-role" formControlName="role">
          <option i18n value="">Todos</option>
          @for (role of roles; track role) {
            <option [value]="role">{{ roleLabels[role] }}</option>
          }
        </select>
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="users-filter-status">Estado</label>
        <select class="dc-input" id="users-filter-status" formControlName="status">
          <option i18n value="">Todos</option>
          @for (status of statuses; track status) {
            <option [value]="status">{{ statusLabels[status] }}</option>
          }
        </select>
      </div>
      <div class="dc-field grow">
        <label i18n class="dc-label" for="users-filter-q">Buscar</label>
        <input class="dc-input" id="users-filter-q" type="search" formControlName="q" autocomplete="off" />
      </div>
      <button i18n class="dc-button dc-button-secondary" type="submit">Filtrar</button>
    </form>

    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    <section class="mt-4" aria-labelledby="users-list-title" [attr.aria-busy]="loading()">
      <h2 i18n id="users-list-title" class="sr-only">Lista de usuarios</h2>
      @if (users(); as users) {
        @if (users.length === 0) {
          <p i18n data-testid="users-empty">No hay usuarios que coincidan con el filtro.</p>
        } @else {
          <ul class="flex flex-col gap-2">
            @for (user of users; track user.id) {
              <li data-testid="user-row" class="dc-card flex flex-wrap items-center gap-x-4 gap-y-1 p-4">
                <a [routerLink]="['/admin/users', user.id]" class="font-medium">{{ user.displayName }}</a>
                <span class="dc-hint">{{ user.userName }}</span>
                <span>{{ roleLabels[user.role] }}</span>
                <span class="dc-badge" [class]="statusClass(user.status)">{{ statusLabels[user.status] }}</span>
                @if (user.locked) {
                  <span i18n class="dc-badge border-amber-600 text-amber-900 dark:border-amber-400 dark:text-amber-200">Bloqueado</span>
                }
              </li>
            }
          </ul>
        }
      }
    </section>
  `,
})
export class UsersPage implements OnInit {
  private readonly api = inject(UserAdminApi);

  protected readonly roles: readonly Role[] = ['user', 'admin', 'superadmin'];
  protected readonly statuses: readonly UserStatus[] = ['pendingactivation', 'active', 'deactivated'];
  protected readonly roleLabels = ROLE_LABELS;
  protected readonly statusLabels = STATUS_LABELS;

  protected readonly filter = inject(NonNullableFormBuilder).group({
    role: '' as Role | '',
    status: '' as UserStatus | '',
    q: '',
  });

  protected readonly users = signal<UserSummary[] | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal<UserMessage | null>(null);
  private lastRequest = 0;

  ngOnInit(): void {
    void this.load();
  }

  /** Only the answer of the last search is shown: an older one that arrives late is discarded. */
  protected async load(): Promise<void> {
    const request = ++this.lastRequest;
    this.loading.set(true);
    this.error.set(null);
    try {
      const users = await firstValueFrom(this.api.list(this.filter.getRawValue()));
      if (request === this.lastRequest) this.users.set(users);
    } catch (error) {
      if (request === this.lastRequest) this.error.set(describeError(toApiError(error)));
    } finally {
      if (request === this.lastRequest) this.loading.set(false);
    }
  }

  protected statusClass(status: UserStatus): string {
    const tone =
      status === 'active'
        ? 'border-green-700 text-green-900 dark:border-green-400 dark:text-green-200'
        : status === 'deactivated'
          ? 'border-gray-500 text-gray-700 dark:border-gray-400 dark:text-gray-300'
          : 'border-blue-700 text-blue-900 dark:border-blue-300 dark:text-blue-200';
    return `dc-badge ${tone}`;
  }
}
