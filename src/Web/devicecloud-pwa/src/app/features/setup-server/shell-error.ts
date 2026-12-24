import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/** Shown instead of the application when the Android app cannot tell its configuration. */
@Component({
  selector: 'app-shell-error',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '',
})
export class ShellError {
  readonly code = input.required<string>();
}
