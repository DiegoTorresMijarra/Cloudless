import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { AssignmentApi } from '../../../shared/api/assignment-api';
import { GroupApi, GroupDetail } from '../../../shared/api/group-api';
import { UserAdminApi } from '../../../shared/api/user-admin-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { FormError } from '../../../shared/ui/form-error';

interface Candidate {
  readonly id: string;
  readonly userName: string;
}

/**
 * `/admin/groups/:id`: members, rename and delete of a group (issue 0095). Nobody adds or removes themselves from here
 * (Q61, Q68): the own account is left out of the selector and has no remove button. An admin can only add the users
 * assigned to them (their own assignments); the superadmin, any active user.
 */
@Component({
  selector: 'app-group-detail-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, FormError],
  template: `
    <p><a i18n routerLink="/admin/groups">Volver a Grupos</a></p>

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }
    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    @if (group(); as group) {
      <h1 class="mt-2">{{ group.name }}</h1>

      <section class="dc-card mt-6" aria-labelledby="group-rename-title">
        <h2 i18n id="group-rename-title">Nombre</h2>
        <form class="mt-4 flex flex-wrap items-end gap-4" [formGroup]="rename" (ngSubmit)="saveName()" i18n-aria-label aria-label="Renombrar el grupo">
          <div class="dc-field grow">
            <label i18n class="dc-label" for="group-rename">Nombre del grupo</label>
            <input class="dc-input" id="group-rename" type="text" formControlName="name" autocomplete="off" maxlength="100" />
          </div>
          <button i18n class="dc-button dc-button-secondary" type="submit" [disabled]="busy()">Guardar el nombre</button>
        </form>
      </section>

      <section class="dc-card mt-6" aria-labelledby="group-members-title">
        <h2 i18n id="group-members-title">Miembros</h2>
        @if (group.members.length === 0) {
          <p i18n class="mt-4" data-testid="group-members-empty">Este grupo no tiene miembros.</p>
        } @else {
          <ul class="mt-4 flex flex-col gap-2">
            @for (member of group.members; track member.userId) {
              <li data-testid="group-member" class="flex flex-wrap items-center gap-x-4 gap-y-1">
                <span class="font-medium">{{ member.displayName }}</span>
                <span class="dc-hint">{{ member.userName }}</span>
                @if (member.userId !== selfId()) {
                  <button i18n
                    class="dc-button dc-button-secondary"
                    type="button"
                    [disabled]="busy()"
                    [attr.aria-label]="removeLabel(member.userName)"
                    (click)="removeMember(member.userId)"
                  >
                    Quitar
                  </button>
                }
              </li>
            }
          </ul>
        }

        <form class="mt-4 flex flex-wrap items-end gap-4" [formGroup]="add" (ngSubmit)="addMember()" i18n-aria-label aria-label="Añadir miembro">
          <div class="dc-field grow">
            <label i18n class="dc-label" for="group-member-select">Añadir un usuario</label>
            <select class="dc-input" id="group-member-select" formControlName="userId">
              <option i18n value="">Elige un usuario</option>
              @for (candidate of candidatesToAdd(); track candidate.id) {
                <option [value]="candidate.id">{{ candidate.userName }}</option>
              }
            </select>
          </div>
          <button i18n class="dc-button dc-button-secondary" type="submit" [disabled]="busy()">Añadir</button>
        </form>
        @if (isAdminOnly()) {
          <p i18n class="dc-hint mt-2">Solo puedes añadir a los usuarios que tienes asignados.</p>
        }
      </section>

      <section class="dc-card mt-6" aria-labelledby="group-delete-title">
        <h2 i18n id="group-delete-title">Eliminar el grupo</h2>
        <p i18n class="dc-hint mt-2">Se quitarán también los permisos que se hubieran concedido al grupo.</p>
        <div class="mt-4">
          <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" (click)="deleteGroup()">Eliminar grupo</button>
        </div>
      </section>
    }
  `,
})
export class GroupDetailPage {
  protected removeLabel(userName: string): string {
    return $localize`Quitar a ${userName}:userName: del grupo`;
  }

  private readonly api = inject(GroupApi);
  private readonly users = inject(UserAdminApi);
  private readonly assignments = inject(AssignmentApi);
  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);
  private readonly router = inject(Router);
  private readonly forms = inject(NonNullableFormBuilder);

  protected readonly group = signal<GroupDetail | null>(null);
  protected readonly candidates = signal<Candidate[]>([]);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);

  protected readonly rename = this.forms.group({ name: '' });
  protected readonly add = this.forms.group({ userId: '' });

  protected readonly selfId = computed(() => this.auth.user()?.id ?? null);
  protected readonly isAdminOnly = computed(() => this.auth.user()?.role === 'admin');
  /** Active users that are not yet members and are not the signed-in account. */
  protected readonly candidatesToAdd = computed(() => {
    const members = new Set(this.group()?.members.map((m) => m.userId));
    const self = this.selfId();
    return this.candidates().filter((c) => c.id !== self && !members.has(c.id));
  });

  private id = '';

  constructor() {
    const subscription = inject(ActivatedRoute).paramMap.subscribe((params) => {
      this.id = params.get('id') ?? '';
      this.group.set(null);
      this.status.set(null);
      this.error.set(null);
      void this.load();
      void this.loadCandidates();
    });
    inject(DestroyRef).onDestroy(() => subscription.unsubscribe());
  }

  protected saveName(): Promise<void> {
    const name = this.rename.getRawValue().name.trim();
    if (name === '') {
      this.error.set({ text: $localize`Escribe el nombre del grupo`, details: [] });
      return Promise.resolve();
    }
    return this.run(this.api.rename(this.id, name), $localize`Nombre guardado`);
  }

  protected async addMember(): Promise<void> {
    const userId = this.add.getRawValue().userId;
    if (userId === '') {
      this.error.set({ text: $localize`Elige un usuario`, details: [] });
      return;
    }
    await this.run(this.api.addMember(this.id, userId), $localize`Miembro añadido`);
    this.add.setValue({ userId: '' });
  }

  protected removeMember(userId: string): Promise<void> {
    return this.run(this.api.removeMember(this.id, userId), $localize`Miembro quitado`);
  }

  /**
   * Confirms, then deletes without `confirm`. If the group has ACEs the server answers `confirmation_required` with
   * `aceCount`: a second confirmation names how many, and only if accepted the delete is repeated with `confirm`.
   */
  protected async deleteGroup(): Promise<void> {
    const group = this.group();
    if (!group || this.busy()) return;
    const first = await this.dialogs.confirm({
      title: $localize`¿Eliminar el grupo ${group.name}?`,
      message: $localize`Se eliminará el grupo y su lista de miembros. Los usuarios no se borran.`,
      confirmLabel: $localize`Eliminar`,
    });
    if (!first) return;
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    try {
      try {
        await firstValueFrom(this.api.delete(this.id), { defaultValue: undefined });
      } catch (error) {
        const apiError = toApiError(error);
        if (apiError.code !== 'confirmation_required' || apiError.aceCount === undefined) throw error;
        const count = apiError.aceCount;
        const second = await this.dialogs.confirm({
          title: $localize`¿Eliminar el grupo ${group.name} con sus permisos?`,
          message: $localize`El grupo aparece en ${count} ${count === 1 ? 'permiso' : 'permisos'} de Nodos. Al eliminarlo se quitarán.`,
          confirmLabel: $localize`Eliminar con sus permisos`,
        });
        if (!second) return;
        await firstValueFrom(this.api.delete(this.id, true), { defaultValue: undefined });
      }
      await this.router.navigate(['/admin/groups']);
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    } finally {
      this.busy.set(false);
    }
  }

  /** Runs an action and, if it succeeds, reloads the group and announces it. On error shows the message and keeps the data. */
  private async run(action: Observable<void>, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    try {
      await firstValueFrom(action, { defaultValue: undefined });
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
      return;
    } finally {
      this.busy.set(false);
    }
    await this.load();
    if (this.error() === null) this.status.set(done);
  }

  private async load(): Promise<void> {
    try {
      const group = await firstValueFrom(this.api.get(this.id));
      this.group.set(group);
      this.rename.setValue({ name: group.name });
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }

  private async loadCandidates(): Promise<void> {
    try {
      if (this.auth.user()?.role === 'superadmin') {
        const users = await firstValueFrom(this.users.list({ role: 'user', status: 'active' }));
        this.candidates.set(users.map((u) => ({ id: u.id, userName: u.userName })));
      } else {
        const mine = await firstValueFrom(this.assignments.mine());
        this.candidates.set(mine.users.map((u) => ({ id: u.userId, userName: u.userName })));
      }
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
