import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { Button } from '../../shared/ui/button';
import { Field, FieldControl } from '../../shared/ui/field';

export interface NameDialogData {
  readonly title: string;
  readonly confirmLabel: string;
  readonly initial: string;
  /** Resolves with the error of the name, which keeps the dialog open, or null. */
  readonly save: (name: string) => Promise<string | null>;
}

/** The name of a new folder or the new name of an element. */
@Component({
  selector: 'app-name-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, Field, FieldControl],
  template: `
    <form class="dc-dialog" novalidate (submit)="submit($event)">
      <h2 id="name-dialog-title">{{ data.title }}</h2>
      <dc-field class="mt-4" [label]="label" [error]="error()">
        <input dcControl class="dc-input" type="text" autocomplete="off" required [value]="name" (input)="write($event)" />
      </dc-field>
      <div class="mt-6 flex flex-wrap justify-end gap-3">
        <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy()" (click)="cancel()" i18n>Cancelar</button>
        <button dcButton type="submit" [disabled]="busy() || !online()">{{ data.confirmLabel }}</button>
      </div>
    </form>
  `,
})
export class NameDialog {
  protected readonly data = inject<NameDialogData>(DIALOG_DATA);
  protected readonly ref = inject<DialogRef<boolean>>(DialogRef);
  protected readonly online = inject(ConnectivityService).online;
  protected readonly label = $localize`Nombre`;
  protected name = this.data.initial;
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal(false);

  protected write(event: Event): void {
    this.name = (event.target as HTMLInputElement).value;
  }

  protected cancel(): void {
    if (!this.busy()) this.ref.close();
  }

  protected async submit(event: Event): Promise<void> {
    event.preventDefault();
    if (this.busy() || !this.online()) return;
    if (this.name === '') return this.error.set($localize`Escribe un nombre`);
    this.busy.set(true);
    this.error.set(null);
    // The server does it whether the dialog is there or not: closing now would pass it off as cancelled.
    this.ref.disableClose = true;
    const error = await this.data.save(this.name);
    this.ref.disableClose = false;
    this.busy.set(false);
    if (error === null) this.ref.close(true);
    else this.error.set(error);
  }
}
