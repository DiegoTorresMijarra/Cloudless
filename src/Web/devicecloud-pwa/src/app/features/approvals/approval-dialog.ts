import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';

export interface DecisionData {
  readonly title: string;
  /** Already sanitised. */
  readonly message: string;
  readonly confirmLabel: string;
  readonly confirmId: string;
  readonly cancelLabel: string;
  readonly cancelId: string;
  /** Asks for «Entiendo lo que se va a hacer» before confirming. */
  readonly needsCheck?: boolean;
}

/** Last question before approving, rejecting or leaving. Issue 0306 adds the password here. */
@Component({
  selector: 'app-approval-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="dc-dialog">
      <h2 id="approval-dialog-title">{{ data.title }}</h2>
      <p class="mt-2 break-words">{{ data.message }}</p>
      @if (data.needsCheck) {
        <label class="dc-touch mt-4 flex items-center gap-2">
          <input type="checkbox" data-testid="understood" [checked]="understood()" (change)="toggle($event)" />
          <span i18n>Entiendo lo que se va a hacer</span>
        </label>
      }
      <div class="mt-6 flex flex-wrap justify-end gap-3">
        <button type="button" class="dc-button dc-button-secondary" [attr.data-testid]="data.cancelId" (click)="answer(false)">{{ data.cancelLabel }}</button>
        <button
          type="button"
          class="dc-button dc-button-primary"
          [attr.data-testid]="data.confirmId"
          [disabled]="data.needsCheck && !understood()"
          (click)="answer(true)"
        >
          {{ data.confirmLabel }}
        </button>
      </div>
    </div>
  `,
})
export class ApprovalDialog {
  protected readonly data = inject<DecisionData>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<boolean>>(DialogRef);
  protected readonly understood = signal(false);

  protected toggle(event: Event): void {
    this.understood.set((event.target as HTMLInputElement).checked);
  }

  protected answer(confirmed: boolean): void {
    this.ref.close(confirmed);
  }
}
