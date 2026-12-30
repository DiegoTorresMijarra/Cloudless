import { ChangeDetectionStrategy, Component } from '@angular/core';

/** `/consent?requestId=…`: the user approves or denies what an OAuth client asks for (issue 0038). */
@Component({
  selector: 'app-consent-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class ConsentPage {}
