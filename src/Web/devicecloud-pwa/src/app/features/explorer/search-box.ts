import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';

/** Search field of the folder bar: reports a term once it is long enough and typing stopped. */
@Component({
  selector: 'app-search-box',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class SearchBox {
  readonly initial = input('');
  readonly term = output<string>();
}
