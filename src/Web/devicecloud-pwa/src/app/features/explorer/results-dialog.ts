import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';

export interface OperationResult {
  readonly name: string;
  readonly ok: boolean;
  readonly message: string;
}

export interface ResultsData {
  readonly title: string;
  readonly results: readonly OperationResult[];
}

/** What happened to each element of an operation on several. */
@Component({
  selector: 'app-results-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="dc-dialog">
      <h2 id="results-title">{{ data.title }}</h2>
      <ul class="mt-3 max-h-[50vh] overflow-auto" tabindex="0" aria-labelledby="results-title">
        @for (result of data.results; track $index) {
          <li data-testid="result" class="border-b border-gray-200 py-2 break-words dark:border-gray-800">
            <span class="font-medium">{{ result.name }}</span
            >:
            <span [class.dc-field-error]="!result.ok">{{ result.message }}</span>
          </li>
        }
      </ul>
      <div class="mt-4 flex justify-end">
        <button i18n type="button" class="dc-button dc-button-primary" (click)="ref.close()">Cerrar</button>
      </div>
    </div>
  `,
})
export class ResultsDialog {
  protected readonly data = inject<ResultsData>(DIALOG_DATA);
  protected readonly ref = inject(DialogRef);
}
