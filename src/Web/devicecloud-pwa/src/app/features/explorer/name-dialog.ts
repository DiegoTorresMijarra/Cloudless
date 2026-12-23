import { ChangeDetectionStrategy, Component } from '@angular/core';

export interface NameDialogData {
  readonly title: string;
  readonly confirmLabel: string;
  readonly initial: string;
  /** Resolves with the error of the name, which keeps the dialog open, or null. */
  readonly save: (name: string) => Promise<string | null>;
}

@Component({
  selector: 'app-name-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '',
})
export class NameDialog {}
