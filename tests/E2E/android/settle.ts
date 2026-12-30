import { until } from './adb';

/**
 * The window of the app for a user in `dumpsys window windows`, with its configuration; null without one. Android
 * relaunches the activity when the theme overlays of a new user change it, and both tell that apart.
 */
export function mainWindow(dump: string, user: string, app: string): string | null {
  const block = dump.split(/(?=^ *Window #\d+ )/m).find((part) => new RegExp(`Window\\{\\w+ u${user} ${app}/`).test(part.split('\n')[0]!));
  if (!block) return null;
  const header = /Window\{[^}]*\}/.exec(block)![0];
  const configuration = /mFullConfiguration=.*/.exec(block)?.[0];
  return configuration ? `${header} ${configuration}` : null;
}

/** Waits until `read` has answered the same for `quietMs`: a condition that lasts, not a pause. */
export async function settled(what: string, read: () => Promise<string | null>, quietMs: number, timeoutMs = 90_000): Promise<string> {
  let value: string | null = null;
  let since = 0;
  return until(
    `${what} to stay the same for ${quietMs} ms`,
    async () => {
      const now = await read();
      if (now !== value) [value, since] = [now, Date.now()];
      return value !== null && Date.now() - since >= quietMs && value;
    },
    timeoutMs,
  );
}

type Shell = (command: string) => Promise<string>;

/**
 * The stops of the app for `reason` that ActivityManager has logged, oldest first. It writes the line while it holds the
 * lock it kills under, so an app started once the line is there is not reached by that kill.
 */
async function stops(shell: Shell, app: string): Promise<{ line: string; reason: string }[]> {
  const log = await shell('logcat -d -b system -v threadtime -s ActivityManager:I');
  return log.split('\n').flatMap((line) => {
    const found = /Force stopping (\S+) appid=\d+ user=-?\d+: (.*)/.exec(line);
    return found?.[1] === app ? [{ line: line.trim(), reason: found[2]!.trim() }] : [];
  });
}

/**
 * Waits for a stop for `reason` that is not one of `old`. Only for that: `am wait-for-broadcast-idle` waits for every
 * queue of the system, and one of another app can stay busy for good.
 */
async function killed(app: string, reason: string, read: () => Promise<string[]>, old: ReadonlySet<string>, timeoutMs: number) {
  await until(`the kill of ${app} (${reason})`, async () => (await read()).some((line) => !old.has(line)), timeoutMs);
}

/**
 * `pm clear` answers before the kill that goes with it has happened: an app started right after it can be killed seconds
 * later. That kill is the one for `clearApplicationUserData`, which the package manager queues before it clears the data.
 */
export async function clearData(shell: Shell, app: string, timeoutMs = 60_000): Promise<void> {
  const reason = 'clearApplicationUserData';
  const read = async () => (await stops(shell, app)).filter((stop) => stop.reason === reason).map((stop) => stop.line);
  const old = new Set(await read());
  await shell(`pm clear ${app}`);
  await killed(app, reason, read, old, timeoutMs);
}

/**
 * The new version is in place before the package manager is done with the old one: it still stops the package, and an
 * app started in between is removed with it, leaving a process without an activity. That stop is the one for
 * `pkg removed`; the one of an install before the data was last cleared does not count.
 */
export async function installSettled(shell: Shell, app: string, timeoutMs = 60_000): Promise<void> {
  await shell('pm wait-for-handler --timeout 60000');
  await shell('pm wait-for-background-handler --timeout 60000');
  const reason = 'pkg removed';
  const read = async () => {
    const all = await stops(shell, app);
    const cleared = all.map((stop) => stop.reason).lastIndexOf('clear data');
    return all.slice(cleared + 1).filter((stop) => stop.reason === reason).map((stop) => stop.line);
  };
  await killed(app, reason, read, new Set(), timeoutMs);
}
