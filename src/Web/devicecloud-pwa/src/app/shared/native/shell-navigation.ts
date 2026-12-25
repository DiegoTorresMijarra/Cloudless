import { Router } from '@angular/router';
import { DeviceCloudBackup, NavigateEvent } from './bridge';

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The screen of a route of the closed list; null when it is not one of them or lacks what it needs. */
function screenOf({ route, params }: NavigateEvent): string | null {
  const id = (value: string | undefined) => (value && UUID.test(value) ? value : null);
  const jobId = id(params.jobId);
  const runId = id(params.runId);
  switch (route) {
    case 'device-status':
    case 'update':
      return '/this-device';
    case 'relink':
      return '/this-device/link';
    case 'job-runs':
      if (runId) return `/runs/${runId}`;
      return jobId ? `/jobs/${jobId}` : null;
    case 'pending-deletions':
      return jobId ? `/jobs/${jobId}` : null;
    default:
      return null;
  }
}

/**
 * Takes the app to the screen of each notification the user taps (app-android.md section 10). Without a Session the
 * guard keeps the screen until the user signs in.
 */
export function followShellNavigation(bridge: DeviceCloudBackup, router: Router): void {
  bridge
    .addListener('navigate', (event) => {
      const url = screenOf(event);
      // The same screen is read again: what the notification is about may have happened since it was loaded.
      if (url) void router.navigateByUrl(url, { onSameUrlNavigation: 'reload' });
    })
    // An app without the event leaves the user on its first screen.
    .catch(() => undefined);
}
