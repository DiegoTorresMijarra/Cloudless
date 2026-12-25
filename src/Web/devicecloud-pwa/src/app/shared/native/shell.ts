import { InjectionToken } from '@angular/core';
import { DeviceCloudBackup, NativePlatform, bridgeErrorCode } from './bridge';
import { NATIVE_PLATFORM } from './native-platform';

/** What the application knows about where it runs, read before it starts (app-android.md section 3.4). */
export interface ShellState {
  readonly native: boolean;
  /** Origin of the server in the Android app; '' in the browser (same origin). */
  readonly apiBaseUrl: string;
  readonly serverUrls: readonly string[];
  readonly appVersion: string | null;
  readonly configured: boolean;
  /** `code` of a `getShellConfig` that failed. */
  readonly failure: string | null;
}

export const BROWSER_SHELL: ShellState = { native: false, apiBaseUrl: '', serverUrls: [], appVersion: null, configured: true, failure: null };

export const SHELL = new InjectionToken<ShellState>('SHELL', { providedIn: 'root', factory: () => BROWSER_SHELL });

export const DEVICE_CLOUD_BACKUP = new InjectionToken<DeviceCloudBackup>('DEVICE_CLOUD_BACKUP', {
  providedIn: 'root',
  factory: () => NATIVE_PLATFORM.bridge,
});

/** Whether a server answers; used to choose between the main URL and the alternative one. */
export type ServerProbe = (baseUrl: string) => Promise<boolean>;

const PROBE_TIMEOUT_MS = 5000;

/** Any answer counts: what matters is whether the server can be reached from this network. */
const answers: ServerProbe = (baseUrl) =>
  fetch(`${baseUrl}/api/setup/status`, { signal: AbortSignal.timeout(PROBE_TIMEOUT_MS) }).then(
    () => true,
    () => false,
  );

/** The one that answered at the start, the main one first; with none, the main one (app-android.md section 3.4). */
async function chooseServer(urls: readonly string[], responds: ServerProbe): Promise<string> {
  if (urls.length < 2) return urls[0] ?? '';
  // Probed at once, read in order of preference: an answer of the main one does not wait for the rest.
  const probes = urls.map(responds);
  for (const [index, probe] of probes.entries()) {
    if (await probe) return urls[index];
  }
  return urls[0];
}

/** Never rejects: a failure of the bridge is part of the state, so that there is a screen for it. */
export async function readShell(platform: NativePlatform = NATIVE_PLATFORM, responds: ServerProbe = answers): Promise<ShellState> {
  if (!platform.native) return BROWSER_SHELL;
  const native: ShellState = { ...BROWSER_SHELL, native: true };
  try {
    const config = await platform.bridge.getShellConfig();
    const serverUrls = config.serverUrls.map((url) => url.replace(/\/+$/, ''));
    const configured = config.configured && serverUrls.length > 0;
    const apiBaseUrl = configured ? await chooseServer(serverUrls, responds) : '';
    return { ...native, apiBaseUrl, serverUrls, appVersion: config.appVersion, configured };
  } catch (error) {
    return { ...native, failure: bridgeErrorCode(error) ?? 'unknown' };
  }
}
