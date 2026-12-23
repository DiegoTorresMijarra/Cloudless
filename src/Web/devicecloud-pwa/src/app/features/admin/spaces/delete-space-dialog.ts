import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { SpaceApi, SpaceDetail } from '../../../shared/api/space-api';
import { FormError } from '../../../shared/ui/form-error';

/** Deletes a Space after its exact name is typed (the server compares it ordinally). Closes with `true` once accepted. */
@Component({
  selector: 'app-delete-space-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormError],
  template: `
    <form class="dc-dialog max-h-[90vh] overflow-y-auto" (submit)="submit($event)" novalidate>
      <h2 id="delete-space-title" class="break-all">{{ title }}</h2>
      <p i18n class="mt-2">Se eliminarán todo su contenido y sus Versiones. No se puede deshacer.</p>
      <p class="mt-2 break-all font-medium">{{ space.name }}</p>
      <div class="dc-field mt-4">
        <label i18n class="dc-label" for="delete-space-name">Escribe el nombre del Espacio para confirmar</label>
        <input class="dc-input" id="delete-space-name" type="text" autocomplete="off" (input)="type($event)" />
      </div>
      <div class="mt-4 empty:hidden"><app-form-error [message]="error()" /></div>
      <div class="mt-6 flex flex-wrap justify-end gap-3">
        <button i18n type="button" class="dc-button dc-button-secondary" [attr.aria-disabled]="busy()" (click)="cancel()">Cancelar</button>
        <button i18n type="submit" class="dc-button dc-button-primary" [disabled]="typed() !== space.name" [attr.aria-disabled]="busy()">Eliminar</button>
      </div>
    </form>
  `,
})
export class DeleteSpaceDialog {
  protected readonly space = inject<SpaceDetail>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<boolean>>(DialogRef);
  private readonly api = inject(SpaceApi);

  protected readonly title = $localize`Eliminar ${this.space.name}`;
  protected readonly typed = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal<UserMessage | null>(null);

  protected type(event: Event): void {
    this.typed.set((event.target as HTMLInputElement).value);
  }

  protected cancel(): void {
    if (!this.busy()) this.ref.close(false);
  }

  protected async submit(event: Event): Promise<void> {
    event.preventDefault();
    if (this.busy() || this.typed() !== this.space.name) return;
    this.busy.set(true);
    this.error.set(null);
    // Closing while it is being accepted would leave the list with a Space that is going away.
    this.ref.disableClose = true;
    try {
      await firstValueFrom(this.api.remove(this.space.id, this.typed()), { defaultValue: undefined });
      this.ref.close(true);
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    } finally {
      this.ref.disableClose = false;
      this.busy.set(false);
    }
  }
}
