export type VersionMismatch = 'app_outdated' | 'server_outdated';

/** `major.minor.patch`, ignoring any suffix. */
function parse(version: string | null): number[] | null {
  const match = /^(\d+)\.(\d+)\.(\d+)/.exec(version ?? '');
  return match ? match.slice(1).map(Number) : null;
}

/** Compares the version of the Android app with the one the server publishes (app-android.md section 3.1). */
export function versionMismatch(appVersion: string | null, serverVersion: string | null): VersionMismatch | null {
  const app = parse(appVersion);
  const server = parse(serverVersion);
  if (!app || !server) return null;
  const difference = server.map((part, i) => part - app[i]).find((d) => d !== 0) ?? 0;
  if (difference === 0) return null;
  return difference > 0 ? 'app_outdated' : 'server_outdated';
}
