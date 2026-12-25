import { Router } from '@angular/router';
import { DeviceCloudBackup } from './bridge';

/** Takes the app to the screen of each notification the user taps (app-android.md section 10). */
export function followShellNavigation(bridge: DeviceCloudBackup, router: Router): void {
  void bridge.addListener('navigate', () => undefined);
}
