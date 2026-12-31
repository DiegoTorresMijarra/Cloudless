import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { samePerson } from '../../../core/auth/same-person';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { Role } from '../../../shared/api/identity-api';
import { UserAdminApi } from '../../../shared/api/user-admin-api';
import { FormError } from '../../../shared/ui/form-error';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { ROLE_LABELS, assignableRoles } from './user-admin-rules';

/**
 * `/admin/users/new`: creates an account pending activation and shows its invitation link once (issue 0036).
 * The link goes straight from the response to the dialog: it is not kept in the component.
 */
@Component({
  selector: 'app-user-create-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, FormError],
  template: `
    <p><a i18n routerLink="/admin/users">Volver a Usuarios</a></p>
    <h1 i18n class="mt-2">Nuevo usuario</h1>
    <p i18n class="dc-hint mt-1">La cuenta queda pendiente hasta que la persona abra el enlace de invitación y elija su contraseña.</p>

    <form class="dc-card mt-6 flex max-w-md flex-col gap-4" [formGroup]="form" (ngSubmit)="create()" novalidate [attr.aria-busy]="saving()">
      <div class="dc-field">
        <label i18n class="dc-label" for="user-create-username">Nombre de usuario</label>
        <input class="dc-input" id="user-create-username" type="text" formControlName="userName" autocomplete="off" autocapitalize="none" spellcheck="false" required aria-describedby="user-create-username-hint" />
        <p i18n class="dc-hint" id="user-create-username-hint">Entre 3 y 64 caracteres: letras sin tildes, números, punto, guion o guion bajo.</p>
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="user-create-display-name">Nombre visible</label>
        <input class="dc-input" id="user-create-display-name" type="text" formControlName="displayName" autocomplete="off" required />
      </div>
      <div class="dc-field">
        <label i18n class="dc-label" for="user-create-role">Rol</label>
        <select class="dc-input" id="user-create-role" formControlName="role">
          @for (role of roles(); track role) {
            <option [value]="role">{{ roleLabels[role] }}</option>
          }
        </select>
      </div>
      <app-form-error [message]="error()" />
      <button i18n class="dc-button dc-button-primary self-start" type="submit" [disabled]="saving()">Crear el usuario</button>
    </form>
  `,
})
export class UserCreatePage {
  private readonly api = inject(UserAdminApi);
  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);
  private readonly router = inject(Router);

  protected readonly roleLabels = ROLE_LABELS;
  protected readonly roles = computed(() => assignableRoles(this.auth.user()?.role ?? 'user'));

  protected readonly form = inject(NonNullableFormBuilder).group({
    userName: ['', Validators.required],
    displayName: ['', Validators.required],
    role: 'user' as Role,
  });

  protected readonly saving = signal(false);
  protected readonly error = signal<UserMessage | null>(null);

  protected async create(): Promise<void> {
    if (this.saving()) return;
    const { userName, displayName, role } = this.form.getRawValue();
    if (userName.trim() === '' || displayName.trim() === '') {
      this.error.set({ text: $localize`Escribe el nombre de usuario y el nombre visible`, details: [] });
      return;
    }
    this.saving.set(true);
    this.error.set(null);
    const stillThere = samePerson(this.auth);
    try {
      const created = await firstValueFrom(this.api.create({ userName: userName.trim(), displayName: displayName.trim(), role }));
      if (!stillThere()) return;
      await this.dialogs.showOneTimeLink({
        title: $localize`Invitación para ${created.user.displayName}`,
        label: $localize`Enlace de invitación`,
        url: created.invitationUrl,
        expiresAt: created.expiresAt,
      });
      // Closed because the Session ended: the person is on /login and stays there.
      if (!this.auth.user()) return;
      await this.router.navigate(['/admin/users', created.user.id]);
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    } finally {
      this.saving.set(false);
    }
  }
}
