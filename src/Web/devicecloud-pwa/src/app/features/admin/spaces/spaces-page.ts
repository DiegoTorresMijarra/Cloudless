import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { SpaceApi, SpaceDetail } from '../../../shared/api/space-api';
import { UserAdminApi, UserSummary } from '../../../shared/api/user-admin-api';
import { SIZE_UNITS, SizeUnit, toBytes } from '../../../shared/ui/byte-size';
import { FormError } from '../../../shared/ui/form-error';
import { formatBytes } from '../../../shared/ui/format';
import { ownerChoices, ownerName, userLabel } from './space-owners';

/** `/admin/spaces`: the Spaces the API shows to the user (an admin gets what they can read), with create and filter (issue 0163). */
@Component({
  selector: 'app-spaces-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, FormError],
  template: `
    <p><a i18n routerLink="/admin">Volver a Administración</a></p>
    <h1 i18n class="mt-2">Espacios</h1>

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }

    <form class="dc-card mt-6 flex flex-wrap items-end gap-4" [formGroup]="create" (ngSubmit)="submitCreate()" novalidate i18n-aria-label aria-label="Crear un Espacio">
      <div class="dc-field grow">
        <label i18n class="dc-label" for="space-name">Nombre</label>
        <input class="dc-input" id="space-name" type="text" formControlName="name" autocomplete="off" />
      </div>
      <div class="dc-field min-w-0 max-w-full">
        <label i18n class="dc-label" for="space-owner">Propietario</label>
        <select class="dc-input" id="space-owner" formControlName="owner">
          <option i18n value="">Elige una persona</option>
          @for (user of choices(); track user.id) {
            <option [value]="user.id">{{ label(user) }}</option>
          }
        </select>
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="space-quota">Cuota</label>
        <input class="dc-input w-32" id="space-quota" type="text" inputmode="decimal" formControlName="quota" autocomplete="off" aria-describedby="space-quota-hint" />
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="space-quota-unit">Unidad de la cuota</label>
        <select class="dc-input" id="space-quota-unit" formControlName="unit">
          @for (unit of units; track unit) {
            <option [value]="unit">{{ unit }}</option>
          }
        </select>
      </div>
      <button i18n class="dc-button dc-button-primary" type="submit" [attr.aria-disabled]="busy()">Crear Espacio</button>
      <p i18n class="dc-hint w-full" id="space-quota-hint">Sin cuota, el Espacio no tiene límite. 1 GB son 1024 MB.</p>
      <div class="w-full empty:hidden"><app-form-error [message]="createError()" /></div>
    </form>

    <div class="dc-field mt-6 max-w-sm">
      <label i18n class="dc-label" for="spaces-filter-owner">Filtrar por propietario</label>
      <select class="dc-input" id="spaces-filter-owner" [value]="filter()" (change)="filterBy($event)">
        <option i18n value="">Todos</option>
        @for (user of filterChoices(); track user.id) {
          <option [value]="user.id">{{ label(user) }}</option>
        }
      </select>
    </div>

    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    <section class="mt-4" aria-labelledby="spaces-list-title" [attr.aria-busy]="loading()">
      <h2 i18n id="spaces-list-title" class="sr-only">Lista de Espacios</h2>
      @if (spaces(); as spaces) {
        @if (spaces.length === 0) {
          <p i18n data-testid="spaces-empty">No hay Espacios que mostrar.</p>
        } @else {
          <ul class="flex flex-col gap-2">
            @for (space of spaces; track space.id) {
              <li data-testid="space-row" class="dc-card flex flex-wrap items-center gap-x-4 gap-y-1 p-4">
                <a [routerLink]="['/admin/spaces', space.id]" class="font-medium break-all">{{ space.name }}</a>
                <span class="dc-hint">{{ space.kind === 'personal' ? personal : shared }}</span>
                <span class="dc-hint">{{ ownerName(space.ownerUserId) }}</span>
                <span class="dc-hint">{{ usage(space) }}</span>
                @if (space.ownerInactiveSince) {
                  <span i18n class="font-medium">Propietario desactivado</span>
                }
              </li>
            }
          </ul>
        }
      }
    </section>
  `,
})
export class SpacesPage implements OnInit {
  private readonly api = inject(SpaceApi);
  private readonly userApi = inject(UserAdminApi);
  private readonly auth = inject(AuthService);
  private readonly forms = inject(NonNullableFormBuilder);

  protected readonly units = SIZE_UNITS;
  protected readonly label = userLabel;
  protected readonly personal = $localize`Personal`;
  protected readonly shared = $localize`Compartido`;

  protected readonly create = this.forms.group({ name: '', owner: '', quota: '', unit: 'GB' as SizeUnit });
  protected readonly spaces = signal<readonly SpaceDetail[] | null>(null);
  protected readonly filter = signal('');
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly createError = signal<UserMessage | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  private readonly users = signal<readonly UserSummary[]>([]);
  protected readonly choices = computed(() => ownerChoices(this.users(), this.auth.user()));
  protected readonly filterChoices = computed(() => ownerChoices(this.users(), this.auth.user(), { inactive: true }));
  private lastRequest = 0;

  ngOnInit(): void {
    void this.loadUsers();
    void this.load();
  }

  protected ownerName(id: string): string {
    return ownerName(id, this.users(), this.auth.user());
  }

  protected usage({ usage }: SpaceDetail): string {
    const used = formatBytes(usage.usedBytes);
    return usage.quotaBytes === null ? $localize`${used}, sin límite` : $localize`${used} de ${formatBytes(usage.quotaBytes)}`;
  }

  protected filterBy(event: Event): void {
    this.filter.set((event.target as HTMLSelectElement).value);
    void this.load();
  }

  protected async submitCreate(): Promise<void> {
    if (this.busy()) return;
    const { name, owner, quota, unit } = this.create.getRawValue();
    const quotaBytes = toBytes(quota, unit);
    this.status.set(null);
    this.createError.set(null);
    const invalid =
      name.trim() === ''
        ? $localize`Escribe el nombre del Espacio`
        : owner === ''
          ? $localize`Elige la persona propietaria`
          : quotaBytes === undefined
            ? $localize`La cuota no es válida: escribe un número o déjala vacía`
            : null;
    if (invalid !== null || quotaBytes === undefined) {
      this.createError.set({ text: invalid!, details: [] });
      return;
    }
    this.busy.set(true);
    try {
      const created = await firstValueFrom(this.api.create({ name: name.trim(), ownerUserId: owner, quotaBytes }));
      this.create.reset();
      this.status.set($localize`Espacio «${created.name}» creado`);
      await this.load();
    } catch (error) {
      this.createError.set(describeError(toApiError(error)));
    } finally {
      this.busy.set(false);
    }
  }

  private async loadUsers(): Promise<void> {
    try {
      this.users.set(await firstValueFrom(this.userApi.list()));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }

  /** Only the answer of the last filter is shown: an older one that arrives late is discarded. */
  private async load(): Promise<void> {
    const request = ++this.lastRequest;
    this.loading.set(true);
    this.error.set(null);
    try {
      const spaces = await firstValueFrom(this.api.listManaged(this.filter() || null));
      if (request === this.lastRequest) this.spaces.set(spaces);
    } catch (error) {
      if (request === this.lastRequest) this.error.set(describeError(toApiError(error)));
    } finally {
      if (request === this.lastRequest) this.loading.set(false);
    }
  }
}
