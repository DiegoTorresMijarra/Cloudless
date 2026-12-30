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

/** `pm clear`, and the wait for what goes with it. */
export async function clearData(shell: Shell, app: string, timeoutMs = 60_000): Promise<void> {
  await shell(`pm clear ${app}`);
  await shell('am wait-for-broadcast-idle');
}

/** After an update installed over the app. */
export async function installSettled(shell: Shell, app: string, timeoutMs = 60_000): Promise<void> {
  await shell('pm wait-for-handler --timeout 60000');
  await shell('pm wait-for-background-handler --timeout 60000');
  await shell('am wait-for-broadcast-idle');
}
