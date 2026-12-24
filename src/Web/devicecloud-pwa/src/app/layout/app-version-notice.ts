import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Non-blocking notice of the Android app when its version and the one of the server differ. */
@Component({
  selector: 'app-version-notice',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '',
})
export class AppVersionNotice {}
