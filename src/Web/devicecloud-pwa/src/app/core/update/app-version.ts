export type VersionMismatch = 'app_outdated' | 'server_outdated';

interface Version {
  readonly numbers: number[];
  /** `rc.1` of `1.5.0-rc.1`; empty in a final version. */
  readonly prerelease: string;
}

/** `major.minor.patch[-prerelease]`, ignoring the build (`+7`). */
function parse(version: string | null): Version | null {
  const match = /^(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?/.exec(version ?? '');
  return match ? { numbers: match.slice(1, 4).map(Number), prerelease: match[4] ?? '' } : null;
}

/** Positive when `a` is newer. A pre-release goes before the final version with the same numbers. */
function compare(a: Version, b: Version): number {
  const difference = a.numbers.map((part, i) => part - b.numbers[i]).find((d) => d !== 0);
  if (difference !== undefined) return difference;
  if (!a.prerelease || !b.prerelease) return Number(!a.prerelease) - Number(!b.prerelease);
  return a.prerelease.localeCompare(b.prerelease, 'en', { numeric: true });
}

/** Compares the version of the Android app with the one the server publishes (app-android.md section 3.1). */
export function versionMismatch(appVersion: string | null, serverVersion: string | null): VersionMismatch | null {
  const app = parse(appVersion);
  const server = parse(serverVersion);
  if (!app || !server) return null;
  const difference = compare(server, app);
  if (difference === 0) return null;
  return difference > 0 ? 'app_outdated' : 'server_outdated';
}
