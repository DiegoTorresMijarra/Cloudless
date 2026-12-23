import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { GroupApi, GroupSummary } from '../../../shared/api/group-api';
import { FormError } from '../../../shared/ui/form-error';

/** `/admin/groups`: the groups the user may manage (an admin only gets their own), with create and search (issue 0095). */
@Component({
  selector: 'app-groups-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, FormError],
  template: `
    <p><a i18n routerLink="/admin">Volver a Administración</a></p>
    <h1 i18n class="mt-2">Grupos</h1>

    <form class="dc-card mt-6 flex flex-wrap items-end gap-4" [formGroup]="create" (ngSubmit)="submitCreate()" i18n-aria-label aria-label="Crear un grupo">
      <div class="dc-field grow">
        <label i18n class="dc-label" for="group-name">Nombre del nuevo grupo</label>
        <input class="dc-input" id="group-name" type="text" formControlName="name" autocomplete="off" maxlength="100" />
      </div>
      <button i18n class="dc-button dc-button-primary" type="submit" [disabled]="busy()">Crear grupo</button>
    </form>

    <form class="dc-card mt-4 flex flex-wrap items-end gap-4" [formGroup]="filter" (ngSubmit)="load()" role="search" i18n-aria-label aria-label="Buscar grupos">
      <div class="dc-field grow">
        <label i18n class="dc-label" for="groups-filter-q">Buscar</label>
        <input class="dc-input" id="groups-filter-q" type="search" formControlName="q" autocomplete="off" />
      </div>
      <button i18n class="dc-button dc-button-secondary" type="submit">Buscar</button>
    </form>

    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    <section class="mt-4" aria-labelledby="groups-list-title" [attr.aria-busy]="loading()">
      <h2 i18n id="groups-list-title" class="sr-only">Lista de grupos</h2>
      @if (groups(); as groups) {
        @if (groups.length === 0) {
          <p i18n data-testid="groups-empty">No hay grupos que coincidan.</p>
        } @else {
          <ul class="flex flex-col gap-2">
            @for (group of groups; track group.id) {
              <li data-testid="group-row" class="dc-card flex flex-wrap items-center gap-x-4 gap-y-1 p-4">
                <a [routerLink]="['/admin/groups', group.id]" class="font-medium">{{ group.name }}</a>
                <span class="dc-hint">{{ group.memberCount }} {{ group.memberCount === 1 ? 'miembro' : 'miembros' }}</span>
              </li>
            }
          </ul>
        }
        @if (nextCursor()) {
          <button i18n class="dc-button dc-button-secondary mt-4" type="button" [disabled]="loading()" (click)="loadMore()">Cargar más</button>
        }
      }
    </section>
  `,
})
export class GroupsPage implements OnInit {
  private readonly api = inject(GroupApi);
  private readonly router = inject(Router);
  private readonly forms = inject(NonNullableFormBuilder);

  protected readonly create = this.forms.group({ name: '' });
  protected readonly filter = this.forms.group({ q: '' });

  protected readonly groups = signal<GroupSummary[] | null>(null);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);
  private lastRequest = 0;

  ngOnInit(): void {
    void this.load();
  }

  /** Only the answer of the last search is shown: an older one that arrives late is discarded. */
  protected load(cursor: string | null = null): Promise<void> {
    return this.fetch(cursor, false);
  }

  protected loadMore(): Promise<void> {
    return this.fetch(this.nextCursor(), true);
  }

  protected async submitCreate(): Promise<void> {
    const name = this.create.getRawValue().name.trim();
    this.error.set(null);
    if (name === '') {
      this.error.set({ text: $localize`Escribe el nombre del grupo`, details: [] });
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    try {
      const created = await firstValueFrom(this.api.create(name));
      await this.router.navigate(['/admin/groups', created.id]);
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    } finally {
      this.busy.set(false);
    }
  }

  private async fetch(cursor: string | null, append: boolean): Promise<void> {
    const request = ++this.lastRequest;
    this.loading.set(true);
    this.error.set(null);
    try {
      const page = await firstValueFrom(this.api.list(this.filter.getRawValue().q, cursor));
      if (request !== this.lastRequest) return;
      this.groups.set(append ? [...(this.groups() ?? []), ...page.items] : page.items);
      this.nextCursor.set(page.nextCursor);
    } catch (error) {
      if (request === this.lastRequest) this.error.set(describeError(toApiError(error)));
    } finally {
      if (request === this.lastRequest) this.loading.set(false);
    }
  }
}
