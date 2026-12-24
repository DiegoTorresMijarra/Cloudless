import { InjectionToken } from '@angular/core';
import { DeviceCloudBackup, NativePlatform } from './bridge';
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

export async function readShell(platform: NativePlatform = NATIVE_PLATFORM, _responds: ServerProbe = async () => true): Promise<ShellState> {
  return BROWSER_SHELL;
}
