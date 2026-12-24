export type VersionMismatch = 'app_outdated' | 'server_outdated';

/** Compares the version of the Android app with the one the server publishes (app-android.md section 3.1). */
export function versionMismatch(appVersion: string | null, serverVersion: string | null): VersionMismatch | null {
  return null;
}
