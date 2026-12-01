import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { UserMessage } from '../../core/http/error-messages';

/** Error of a form or an action, announced when it appears. Text only: never HTML from the server. */
@Component({
  selector: 'app-form-error',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (message(); as message) {
      <div role="alert" class="dc-alert" [attr.id]="errorId() || null">
        <p>{{ message.text }}</p>
        @if (message.details.length > 0) {
          <ul class="mt-1 list-disc ps-5">
            @for (detail of message.details; track detail) {
              <li>{{ detail }}</li>
            }
          </ul>
        }
      </div>
    }
  `,
})
export class FormError {
  readonly message = input<UserMessage | null>(null);
  readonly errorId = input<string>('');
}
