import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

/** From this length on, the text gets its own scrolling block. */
const LONG_TEXT = 300;

/**
 * Someone else's text that must be read whole (approvals): never cut. A long one scrolls inside a block that the
 * keyboard reaches. The caller sanitises it.
 */
@Component({
  selector: 'app-long-text',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `
    @if (long()) {
      <div
        class="max-h-48 overflow-y-auto break-words rounded border border-gray-300 p-2 dark:border-gray-600"
        data-testid="long-text"
        tabindex="0"
        role="group"
        [attr.aria-label]="label()"
      >
        {{ value() }}
      </div>
    } @else {
      <div class="break-words">{{ value() }}</div>
    }
  `,
})
export class LongText {
  readonly value = input.required<string>();
  /** Accessible name of the scrolling block. */
  readonly label = input.required<string>();
  protected readonly long = computed(() => this.value().length > LONG_TEXT);
}
