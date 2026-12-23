import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';

export interface MessageData {
  readonly title: string;
  readonly message: string;
}

/** Something to read and close. */
@Component({
  selector: 'app-message-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="dc-dialog">
      <h2 id="message-title">{{ data.title }}</h2>
      <p class="mt-2">{{ data.message }}</p>
      <div class="mt-6 flex justify-end">
        <button i18n type="button" class="dc-button dc-button-primary" (click)="ref.close()">Cerrar</button>
      </div>
    </div>
  `,
})
export class MessageDialog {
  protected readonly data = inject<MessageData>(DIALOG_DATA);
  protected readonly ref = inject(DialogRef);
}
