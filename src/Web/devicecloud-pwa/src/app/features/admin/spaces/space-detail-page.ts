import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, InjectionToken, Injector, afterNextRender, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Observable, firstValueFrom, map } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { SpaceApi, SpaceDetail } from '../../../shared/api/space-api';
import { UserAdminApi, UserSummary } from '../../../shared/api/user-admin-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { SIZE_UNITS, SizeUnit, splitBytes, toBytes } from '../../../shared/ui/byte-size';
import { FormError } from '../../../shared/ui/form-error';
import { formatBytes } from '../../../shared/ui/format';
import { VersioningFields } from '../../../shared/ui/versioning-fields';
import { MAX_DAYS, PolicyText, parseLimit, policyText, readPolicy, shrinkConfirmation } from '../../../shared/ui/versioning-policy';
import { DeleteSpaceDialog } from './delete-space-dialog';
import { ownerChoices, ownerName, userLabel } from './space-owners';

/** How a Space being deleted is followed: the server purges it in the background (every 5 minutes at most). */
export const SPACE_DELETION_POLL = new InjectionToken<{ readonly ms: number; readonly attempts: number }>('SPACE_DELETION_POLL', {
  providedIn: 'root',
  factory: () => ({ ms: 5000, attempts: 72 }),
});

type Section = 'name' | 'quota' | 'versioning' | 'trash' | 'owner' | 'delete';

/**
 * `/admin/spaces/:id` (issues 0163 and 0164): name, quota, versioning, trash, owner and deletion of one Space. Each action shows its error next to
 * its button, and the buttons stay focusable while it runs.
 */
@Component({
  selector: 'app-space-detail-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink, FormError, VersioningFields],
  template: `
    <p><a i18n routerLink="/admin/spaces" data-testid="back">Volver a Espacios</a></p>
    <div class="mt-4 empty:hidden"><app-form-error [message]="loadError()" /></div>
    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }
    @if (gone()) {
      <p i18n role="status" class="dc-status mt-4">El Espacio se ha eliminado.</p>
    }

    @if (space(); as space) {
      <h1 class="mt-2 break-all">{{ space.name }}</h1>
      <dl class="mt-4 grid grid-cols-[auto_1fr] gap-x-6 gap-y-2">
        <dt i18n class="font-medium">Tipo</dt>
        <dd>{{ space.kind === 'personal' ? personal : shared }}</dd>
        <dt i18n class="font-medium">Propietario</dt>
        <dd data-testid="space-owner">
          {{ ownerName() }}
          @if (space.ownerInactiveSince) {
            <span i18n class="font-medium">(desactivado)</span>
          }
        </dd>
        <dt i18n class="font-medium">Uso</dt>
        <dd>{{ usage() }}</dd>
      </dl>

      @if (space.state === 'deleting') {
        <section class="dc-card mt-6" data-testid="space-deleting" tabindex="-1">
          <p i18n role="status" class="font-medium">Eliminándose. El contenido se borra en segundo plano.</p>
          @if (exhausted()) {
            <p i18n class="mt-2">Está tardando más de lo habitual.</p>
            <button i18n class="dc-button dc-button-secondary mt-3" type="button" (click)="checkAgain()">Comprobar otra vez</button>
          }
        </section>
      } @else {
        <section class="dc-card mt-6" aria-labelledby="space-name-title">
          <h2 i18n id="space-name-title">Nombre</h2>
          <form class="mt-4 flex flex-wrap items-end gap-4" (submit)="rename($event)" novalidate>
            <div class="dc-field grow">
              <label i18n class="dc-label" for="space-name">Nombre</label>
              <input class="dc-input" id="space-name" type="text" [formControl]="form.controls.name" autocomplete="off" />
            </div>
            <button i18n class="dc-button dc-button-secondary" type="submit" [attr.aria-disabled]="busy()">Cambiar el nombre</button>
            <div class="w-full empty:hidden"><app-form-error [message]="errorOf('name')" /></div>
          </form>
        </section>

        <section class="dc-card mt-6" aria-labelledby="space-quota-title">
          <h2 i18n id="space-quota-title">Límite de almacenamiento</h2>
          <form class="mt-4 flex flex-wrap items-end gap-4" (submit)="saveQuota($event)" novalidate>
            <div class="dc-field">
              <label i18n class="dc-label" for="space-quota">Cuota</label>
              <input class="dc-input w-32" id="space-quota" type="text" inputmode="decimal" [formControl]="form.controls.quota" autocomplete="off" aria-describedby="space-quota-hint" />
            </div>
            <div class="dc-field">
              <label i18n class="dc-label" for="space-quota-unit">Unidad de la cuota</label>
              <select class="dc-input" id="space-quota-unit" [formControl]="form.controls.unit">
                @for (unit of units; track unit) {
                  <option [value]="unit">{{ unit }}</option>
                }
              </select>
            </div>
            <button i18n class="dc-button dc-button-secondary" type="submit" [attr.aria-disabled]="busy()">Guardar la cuota</button>
            <p i18n class="dc-hint w-full" id="space-quota-hint">Sin cuota, el Espacio no tiene límite. 1 GB son 1024 MB.</p>
            <div class="w-full empty:hidden"><app-form-error [message]="errorOf('quota')" /></div>
          </form>
        </section>

        <section class="dc-card mt-6" aria-labelledby="space-versioning-title">
          <h2 i18n id="space-versioning-title">Versionado</h2>
          <p i18n class="mt-2">Las carpetas con política propia no cambian. La Versión actual nunca se elimina.</p>
          <form class="mt-4 flex flex-wrap items-end gap-4" (submit)="saveVersioning($event)" novalidate>
            <app-versioning-fields prefix="space" [value]="policy()" (valueChange)="editPolicy($event)" />
            <button i18n class="dc-button dc-button-secondary" type="submit" [attr.aria-disabled]="busy()">Guardar el versionado</button>
            <div class="w-full empty:hidden"><app-form-error [message]="errorOf('versioning')" /></div>
          </form>
        </section>

        <section class="dc-card mt-6" aria-labelledby="space-trash-title">
          <h2 i18n id="space-trash-title">Papelera</h2>
          <form class="mt-4 flex flex-wrap items-end gap-4" (submit)="saveTrashDays($event)" novalidate>
            <div class="dc-field">
              <label i18n class="dc-label" for="space-trash-days">Días en la papelera</label>
              <input class="dc-input w-32" id="space-trash-days" type="text" inputmode="numeric" [formControl]="form.controls.trashDays" autocomplete="off" aria-describedby="space-trash-hint" />
            </div>
            <button i18n class="dc-button dc-button-secondary" type="submit" [attr.aria-disabled]="busy()">Guardar los días de papelera</button>
            <p i18n class="dc-hint w-full" id="space-trash-hint">De 1 a {{ maxDays }} días antes de borrar definitivamente.</p>
            <div class="w-full empty:hidden"><app-form-error [message]="errorOf('trash')" /></div>
          </form>
        </section>

        @if (space.kind === 'shared') {
          <section class="dc-card mt-6" aria-labelledby="space-owner-title">
            <h2 i18n id="space-owner-title">Cambio de propietario</h2>
            <form class="mt-4 flex flex-wrap items-end gap-4" (submit)="changeOwner($event)" novalidate>
              <div class="dc-field min-w-0 max-w-full">
                <label i18n class="dc-label" for="space-owner">Propietario</label>
                <select class="dc-input" id="space-owner" [formControl]="form.controls.owner">
                  <option i18n value="">Elige una persona</option>
                  @for (user of choices(); track user.id) {
                    <option [value]="user.id">{{ label(user) }}</option>
                  }
                </select>
              </div>
              <button i18n class="dc-button dc-button-secondary" type="submit" [attr.aria-disabled]="busy()">Cambiar el propietario</button>
              <div class="w-full empty:hidden"><app-form-error [message]="errorOf('owner')" /></div>
            </form>
          </section>
        }

        @if (canDelete()) {
          <section class="dc-card mt-6" aria-labelledby="space-delete-title">
            <h2 i18n id="space-delete-title">Eliminación</h2>
            <p i18n class="mt-2">Elimina el Espacio con todo su contenido.</p>
            <button i18n class="dc-button dc-button-secondary mt-3" type="button" [attr.aria-disabled]="busy()" (click)="remove()">Eliminar el Espacio…</button>
            <div class="mt-3 empty:hidden"><app-form-error [message]="errorOf('delete')" /></div>
          </section>
        }
      }
    }
  `,
})
export class SpaceDetailPage {
  private readonly api = inject(SpaceApi);
  private readonly userApi = inject(UserAdminApi);
  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);
  private readonly poll = inject(SPACE_DELETION_POLL);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  protected readonly units = SIZE_UNITS;
  protected readonly maxDays = MAX_DAYS;
  protected readonly label = userLabel;
  protected readonly personal = $localize`Personal`;
  protected readonly shared = $localize`Compartido`;
  protected readonly form = inject(NonNullableFormBuilder).group({ name: '', quota: '', unit: 'GB' as SizeUnit, owner: '', trashDays: '' });
  protected readonly policy = signal<PolicyText>({ enabled: true, maxVersions: '', maxAgeDays: '' });
  private policyEdited = false;

  protected readonly space = signal<SpaceDetail | null>(null);
  protected readonly gone = signal(false);
  protected readonly exhausted = signal(false);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly loadError = signal<UserMessage | null>(null);
  private readonly failure = signal<{ section: Section; message: UserMessage } | null>(null);
  private readonly users = signal<readonly UserSummary[]>([]);

  protected readonly choices = computed(() => ownerChoices(this.users(), this.auth.user()));
  protected readonly ownerName = computed(() => ownerName(this.space()?.ownerUserId ?? '', this.users(), this.auth.user()));
  protected readonly usage = computed(() => {
    const usage = this.space()?.usage;
    if (!usage) return '';
    const used = formatBytes(usage.usedBytes);
    return usage.quotaBytes === null ? $localize`${used}, sin límite` : $localize`${used} de ${formatBytes(usage.quotaBytes)}`;
  });
  /** A personal Space is only deleted by the superadmin, once its owner is deactivated (the server refuses the rest). */
  protected readonly canDelete = computed(() => {
    const space = this.space();
    return !!space && (space.kind === 'shared' || (space.ownerInactiveSince !== null && this.auth.user()?.role === 'superadmin'));
  });

  private id = '';
  private attempts = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private destroyed = false;

  constructor() {
    const subscription = inject(ActivatedRoute).paramMap.subscribe((params) => {
      this.id = params.get('id') ?? '';
      this.stopPolling();
      this.attempts = 0;
      this.space.set(null);
      this.gone.set(false);
      this.exhausted.set(false);
      this.status.set(null);
      this.loadError.set(null);
      this.failure.set(null);
      this.form.reset();
      this.policyEdited = false;
      void this.loadUsers();
      void this.load();
    });
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.stopPolling();
      subscription.unsubscribe();
    });
  }

  protected errorOf(section: Section): UserMessage | null {
    const failure = this.failure();
    return failure?.section === section ? failure.message : null;
  }

  protected rename(event: Event): Promise<void> {
    event.preventDefault();
    const name = this.form.controls.name.value.trim();
    if (name === '') return this.refuse('name', $localize`Escribe el nombre del Espacio`);
    return this.save('name', () => this.api.rename(this.id, name), $localize`Nombre guardado`);
  }

  protected saveQuota(event: Event): Promise<void> {
    event.preventDefault();
    const original = this.space()!.usage.quotaBytes;
    const { quota, unit } = this.form.getRawValue();
    const shown = original === null ? null : splitBytes(original);
    // The field shows a rounded value: if it was not edited, the exact bytes are sent back.
    const bytes = shown && quota === shown.value && unit === shown.unit ? original : toBytes(quota, unit);
    if (bytes === undefined) return this.refuse('quota', $localize`La cuota no es válida: escribe un número o déjala vacía`);
    return this.save('quota', () => this.api.setQuota(this.id, bytes), $localize`Cuota guardada`);
  }

  protected editPolicy(policy: PolicyText): void {
    this.policyEdited = true;
    this.policy.set(policy);
  }

  protected async saveVersioning(event: Event): Promise<void> {
    event.preventDefault();
    const policy = readPolicy(this.policy());
    if (!policy) return this.refuse('versioning', $localize`Escribe un número entero o deja el campo vacío`);
    if (!this.start()) return;
    try {
      const saved = await this.dialogs.sendWithConfirmation(
        // `204` has no body: mapped so that null only means cancelled.
        (confirm) => this.api.setVersioning(this.id, policy, confirm).pipe(map(() => true)),
        (error) => shrinkConfirmation(error.affectedVersions ?? 0),
      );
      if (saved === null) return;
      this.policyEdited = false;
      await this.load();
      this.status.set($localize`Versionado guardado`);
    } catch (error) {
      this.failure.set({ section: 'versioning', message: describeError(toApiError(error)) });
    } finally {
      this.busy.set(false);
    }
  }

  protected saveTrashDays(event: Event): Promise<void> {
    event.preventDefault();
    const days = parseLimit(this.form.controls.trashDays.value);
    if (typeof days !== 'number') return this.refuse('trash', $localize`Escribe los días como un número entero`);
    return this.save('trash', () => this.api.setTrashDays(this.id, days), $localize`Días de papelera guardados`);
  }

  protected async changeOwner(event: Event): Promise<void> {
    event.preventDefault();
    const shown = this.space()!.ownerUserId;
    const chosen = this.form.controls.owner.value;
    if (chosen === '' || chosen === shown) return this.refuse('owner', $localize`Elige otra persona como propietario`);
    if (!this.start()) return;
    try {
      // The server does not take the expected owner: it is read again so another change is not silently overwritten.
      const fresh = await firstValueFrom(this.api.get(this.id));
      if (fresh.ownerUserId !== shown) {
        this.form.controls.owner.markAsPristine();
        this.apply(fresh);
        this.failure.set({ section: 'owner', message: describeError({ status: 409, code: 'space_owner_changed', reasons: [], retryAfterSeconds: null }) });
        return;
      }
      await firstValueFrom(this.api.changeOwner(this.id, chosen), { defaultValue: undefined });
      this.form.controls.owner.markAsPristine();
      await this.load();
      this.status.set($localize`Propietario cambiado`);
    } catch (error) {
      const apiError = toApiError(error);
      if (apiError.code === 'space_owner_changed') {
        this.form.controls.owner.markAsPristine();
        await this.load();
      }
      this.failure.set({ section: 'owner', message: describeError(apiError) });
    } finally {
      this.busy.set(false);
    }
  }

  protected async remove(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    this.status.set(null);
    const accepted = await this.dialogs.open<boolean, SpaceDetail>(DeleteSpaceDialog, { data: this.space()!, labelledBy: 'delete-space-title' });
    if (!accepted) return;
    // Accepted: from here on a 404 means the purge is over.
    this.space.update((space) => space && { ...space, state: 'deleting' });
    await this.load();
    // The button that opened the dialog is gone with the rest of the actions.
    if (!this.gone()) this.focus('[data-testid="space-deleting"]');
  }

  protected checkAgain(): void {
    this.attempts = 0;
    this.exhausted.set(false);
    this.focus('[data-testid="space-deleting"]');
    void this.load();
  }

  private refuse(section: Section, text: string): Promise<void> {
    this.status.set(null);
    this.failure.set({ section, message: { text, details: [] } });
    return Promise.resolve();
  }

  private start(): boolean {
    if (this.busy()) return false;
    this.busy.set(true);
    this.status.set(null);
    this.failure.set(null);
    return true;
  }

  private async save(section: 'name' | 'quota' | 'trash', action: () => Observable<void>, done: string): Promise<void> {
    if (!this.start()) return;
    try {
      await firstValueFrom(action(), { defaultValue: undefined });
      if (section === 'name') this.form.controls.name.markAsPristine();
      else if (section === 'trash') this.form.controls.trashDays.markAsPristine();
      else {
        this.form.controls.quota.markAsPristine();
        this.form.controls.unit.markAsPristine();
      }
      await this.load();
      this.status.set(done);
    } catch (error) {
      this.failure.set({ section, message: describeError(toApiError(error)) });
    } finally {
      this.busy.set(false);
    }
  }

  /** Shows what the server has; fields the user is editing keep what they typed. */
  private apply(space: SpaceDetail): void {
    this.space.set(space);
    const { name, quota, unit, owner, trashDays } = this.form.controls;
    if (trashDays.pristine) trashDays.setValue(String(space.trashDays));
    if (!this.policyEdited) this.policy.set(policyText(space.versioning));
    if (name.pristine) name.setValue(space.name);
    if (quota.pristine && unit.pristine) {
      const size = space.usage.quotaBytes === null ? { value: '', unit: 'GB' as SizeUnit } : splitBytes(space.usage.quotaBytes);
      quota.setValue(size.value);
      unit.setValue(size.unit);
    }
    if (owner.pristine) owner.setValue(space.ownerUserId);
  }

  private async loadUsers(): Promise<void> {
    try {
      this.users.set(await firstValueFrom(this.userApi.list()));
    } catch (error) {
      this.loadError.set(describeError(toApiError(error)));
    }
  }

  private async load(): Promise<void> {
    this.stopPolling();
    const id = this.id;
    try {
      const space = await firstValueFrom(this.api.get(id));
      if (id !== this.id) return;
      this.loadError.set(null);
      this.apply(space);
      if (space.state === 'deleting') this.schedule();
    } catch (error) {
      if (id !== this.id) return;
      const apiError = toApiError(error);
      const deleting = this.space()?.state === 'deleting';
      if (deleting && apiError.status === 404) {
        this.space.set(null);
        this.gone.set(true);
        this.focus('[data-testid="back"]');
        return;
      }
      this.loadError.set(describeError(apiError));
      if (deleting) this.schedule();
    }
  }

  private schedule(): void {
    if (this.destroyed) return;
    if (this.attempts >= this.poll.attempts) {
      this.exhausted.set(true);
      return;
    }
    this.attempts++;
    this.timer = setTimeout(() => void this.load(), this.poll.ms);
  }

  private stopPolling(): void {
    clearTimeout(this.timer);
  }

  private focus(selector: string): void {
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus(), { injector: this.injector });
  }
}
