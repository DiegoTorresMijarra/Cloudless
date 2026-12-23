import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { Observable, firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { AdminAssignments, AssignmentApi, AssignmentOrigin, SpaceOption } from '../../../shared/api/assignment-api';
import { UserAdminApi } from '../../../shared/api/user-admin-api';
import { FormError } from '../../../shared/ui/form-error';

const ORIGIN_LABELS: Record<AssignmentOrigin, string> = {
  manual: $localize`Manual`,
  created_by_admin: $localize`Creado por el admin`,
  role_changed: $localize`Cambio de rol`,
  space_deleted: $localize`Espacio eliminado`,
  owner_assigned: $localize`Por su propietario`,
};

interface UserOption {
  readonly id: string;
  readonly userName: string;
}

/**
 * Assignments of an admin (issue 0095). With `adminId` the superadmin manages them; with `null` an admin reads their own
 * (`GET /api/me/assignments`) and sees no forms or buttons. The Espacios reached through an assigned owner
 * (`owner_assigned`, Q53) are listed apart and cannot be removed: they go away when the user is unassigned.
 */
@Component({
  selector: 'app-admin-assignments-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, FormError],
  template: `
    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    <h3 i18n class="mt-4">Espacios asignados</h3>
    @if (explicitSpaces().length === 0) {
      <p i18n class="dc-hint mt-2" data-testid="assigned-spaces-empty">No tiene Espacios asignados directamente.</p>
    } @else {
      <ul class="mt-2 flex flex-col gap-2">
        @for (space of explicitSpaces(); track space.spaceId) {
          <li class="flex flex-wrap items-center gap-3" data-testid="assigned-space" [attr.data-origin]="space.origin">
            <span class="font-medium">{{ space.name }}</span>
            <span class="dc-badge">{{ originLabel(space.origin) }}</span>
            @if (writable()) {
              <button i18n
                class="dc-button dc-button-secondary"
                type="button"
                [disabled]="busy()"
                [attr.aria-label]="removeSpaceLabel(space.name)"
                (click)="unassignSpace(space.spaceId)"
              >
                Quitar
              </button>
            }
          </li>
        }
      </ul>
    }

    @if (ownerSpaces().length > 0) {
      <h3 i18n class="mt-4">Espacios por la asignación de su propietario</h3>
      <ul class="mt-2 flex flex-col gap-2">
        @for (space of ownerSpaces(); track space.spaceId) {
          <li class="flex flex-wrap items-center gap-3" data-testid="owner-assigned-space" data-origin="owner_assigned">
            <span class="font-medium">{{ space.name }}</span>
            <span i18n class="dc-hint">a través de {{ ownerName(space.viaUserId) }}</span>
          </li>
        }
      </ul>
    }

    @if (writable()) {
      <form class="mt-4 flex flex-wrap items-end gap-4" [formGroup]="spaceForm" (ngSubmit)="assignSpace()" i18n-aria-label aria-label="Asignar un Espacio">
        <div class="dc-field grow">
          <label i18n class="dc-label" for="assign-space-select">Asignar un Espacio</label>
          <select class="dc-input" id="assign-space-select" formControlName="spaceId">
            <option i18n value="">Elige un Espacio</option>
            @for (space of spacesToAssign(); track space.id) {
              <option [value]="space.id">{{ space.name }}</option>
            }
          </select>
        </div>
        <button i18n class="dc-button dc-button-secondary" type="submit" [disabled]="busy()">Asignar</button>
      </form>
    }

    <h3 i18n class="mt-6">Usuarios asignados</h3>
    @if (assignments().users.length === 0) {
      <p i18n class="dc-hint mt-2" data-testid="assigned-users-empty">No tiene usuarios asignados.</p>
    } @else {
      <ul class="mt-2 flex flex-col gap-2">
        @for (assigned of assignments().users; track assigned.userId) {
          <li class="flex flex-wrap items-center gap-3" data-testid="assigned-user" [attr.data-origin]="assigned.origin">
            <span class="font-medium">{{ assigned.userName }}</span>
            <span class="dc-badge">{{ originLabel(assigned.origin) }}</span>
            @if (writable()) {
              <button i18n
                class="dc-button dc-button-secondary"
                type="button"
                [disabled]="busy()"
                [attr.aria-label]="removeUserLabel(assigned.userName)"
                (click)="unassignUser(assigned.userId)"
              >
                Quitar
              </button>
            }
          </li>
        }
      </ul>
    }

    @if (writable()) {
      <form class="mt-4 flex flex-wrap items-end gap-4" [formGroup]="userForm" (ngSubmit)="assignUser()" i18n-aria-label aria-label="Asignar un usuario">
        <div class="dc-field grow">
          <label i18n class="dc-label" for="assign-user-select">Asignar un usuario</label>
          <select class="dc-input" id="assign-user-select" formControlName="userId">
            <option i18n value="">Elige un usuario</option>
            @for (candidate of usersToAssign(); track candidate.id) {
              <option [value]="candidate.id">{{ candidate.userName }}</option>
            }
          </select>
        </div>
        <button i18n class="dc-button dc-button-secondary" type="submit" [disabled]="busy()">Asignar</button>
      </form>
    }
  `,
})
export class AdminAssignmentsPanel {
  protected removeUserLabel(userName: string): string {
    return $localize`Quitar al usuario ${userName}:userName:`;
  }

  protected removeSpaceLabel(name: string): string {
    return $localize`Quitar el Espacio ${name}:name:`;
  }

  private readonly api = inject(AssignmentApi);
  private readonly users = inject(UserAdminApi);
  private readonly forms = inject(NonNullableFormBuilder);

  /** The admin whose assignments are managed, or `null` for the signed-in admin's own (read-only). */
  readonly adminId = input.required<string | null>();

  protected readonly assignments = signal<AdminAssignments>({ spaces: [], users: [] });
  protected readonly spaceOptions = signal<SpaceOption[]>([]);
  protected readonly userOptions = signal<UserOption[]>([]);
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);

  protected readonly spaceForm = this.forms.group({ spaceId: [''] });
  protected readonly userForm = this.forms.group({ userId: [''] });

  protected readonly writable = computed(() => this.adminId() !== null);
  protected readonly explicitSpaces = computed(() => this.assignments().spaces.filter((s) => s.origin !== 'owner_assigned'));
  protected readonly ownerSpaces = computed(() => this.assignments().spaces.filter((s) => s.origin === 'owner_assigned'));
  protected readonly spacesToAssign = computed(() => {
    const taken = new Set(this.explicitSpaces().map((s) => s.spaceId));
    return this.spaceOptions().filter((s) => !taken.has(s.id));
  });
  protected readonly usersToAssign = computed(() => {
    const taken = new Set(this.assignments().users.map((u) => u.userId));
    return this.userOptions().filter((u) => u.id !== this.adminId() && !taken.has(u.id));
  });

  constructor() {
    effect(() => {
      const adminId = this.adminId();
      untracked(() => void this.loadAll(adminId));
    });
  }

  protected originLabel(origin: AssignmentOrigin): string {
    return ORIGIN_LABELS[origin];
  }

  protected ownerName(userId: string | null | undefined): string {
    const found = this.assignments().users.find((u) => u.userId === userId) ?? this.userOptions().find((u) => u.id === userId);
    return (found && ('userName' in found ? found.userName : '')) || (userId ?? $localize`su propietario`);
  }

  protected assignSpace(): Promise<void> {
    const spaceId = this.spaceForm.getRawValue().spaceId;
    if (spaceId === '') {
      this.error.set({ text: $localize`Elige un Espacio`, details: [] });
      return Promise.resolve();
    }
    return this.change((id) => this.api.assignSpace(id, spaceId), () => this.spaceForm.reset());
  }

  protected unassignSpace(spaceId: string): Promise<void> {
    return this.change((id) => this.api.unassignSpace(id, spaceId));
  }

  protected assignUser(): Promise<void> {
    const userId = this.userForm.getRawValue().userId;
    if (userId === '') {
      this.error.set({ text: $localize`Elige un usuario`, details: [] });
      return Promise.resolve();
    }
    return this.change((id) => this.api.assignUser(id, userId), () => this.userForm.reset());
  }

  protected unassignUser(userId: string): Promise<void> {
    return this.change((id) => this.api.unassignUser(id, userId));
  }

  /** Runs a change and reloads the assignments; on error shows the message of the code and keeps the list as it was. */
  private async change(action: (adminId: string) => Observable<void>, after?: () => void): Promise<void> {
    const adminId = this.adminId();
    if (adminId === null || this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(action(adminId), { defaultValue: undefined });
      after?.();
      this.assignments.set(await firstValueFrom(this.api.listFor(adminId)));
    } catch (error) {
      const apiError = toApiError(error);
      this.error.set(describeError(apiError, { viaUserName: this.viaName(apiError.viaUserId) }));
    } finally {
      this.busy.set(false);
    }
  }

  private viaName(userId: string | undefined): string | undefined {
    if (!userId) return undefined;
    const name = this.ownerName(userId);
    return name === userId ? undefined : name;
  }

  private async loadAll(adminId: string | null): Promise<void> {
    this.error.set(null);
    try {
      if (adminId === null) {
        this.assignments.set(await firstValueFrom(this.api.mine()));
        return;
      }
      const [assignments, spaces, users] = await Promise.all([
        firstValueFrom(this.api.listFor(adminId)),
        firstValueFrom(this.api.listSpaces()),
        firstValueFrom(this.users.list({ role: 'user', status: 'active' })),
      ]);
      this.assignments.set(assignments);
      this.spaceOptions.set(spaces);
      this.userOptions.set(users.map((u) => ({ id: u.id, userName: u.userName })));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
