import { Router } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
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
 * A Job or a Run is of the account the phone copies for: whoever else is signed in goes to «Este móvil», which says so.
 * Without a Session there is nobody to compare with yet.
 */
async function ofAnotherAccount(url: string, bridge: DeviceCloudBackup, auth: AuthService): Promise<boolean> {
  if (!url.startsWith('/jobs/') && !url.startsWith('/runs/')) return false;
  try {
    if (!(await auth.ensureSession())) return false;
    const owner = (await bridge.getDeviceStatus()).ownerUserName?.toLowerCase();
    return owner !== undefined && owner !== auth.user()?.userName.toLowerCase();
  } catch {
    // Not knowing whose phone it is leaves the answer to the server.
    return false;
  }
}

/**
 * Takes the app to the screen of each notification the user taps (app-android.md section 10). Without a Session the
 * guard keeps the screen until the user signs in.
 */
export function followShellNavigation(bridge: DeviceCloudBackup, router: Router, auth: AuthService): void {
  bridge
    .addListener('navigate', async (event) => {
      const screen = screenOf(event);
      if (!screen) return;
      const url = (await ofAnotherAccount(screen, bridge, auth)) ? '/this-device' : screen;
      // The same screen is read again: what the notification is about may have happened since it was loaded.
      await router.navigateByUrl(url, { onSameUrlNavigation: 'reload' });
    })
    // An app without the event leaves the user on its first screen.
    .catch(() => undefined);
}
