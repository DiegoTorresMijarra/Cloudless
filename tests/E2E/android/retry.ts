/** What a wait reads before acting, and how often it may act again. */

/** Whether the activity in front is one of this app for this user, in `dumpsys activity activities`. */
export function inFront(dump: string, user: string, app: string): boolean {
  return topLines(dump).some((line) => line.includes(` u${user} ${app}/`));
}

function topLines(dump: string): string[] {
  const lines = dump.split('\n');
  // Android 10 only says which is resumed in each stack, without one for the top of them all.
  const top = lines.filter((line) => line.includes('topResumedActivity'));
  return top.length > 0 ? top : lines.filter((line) => line.includes('mResumedActivity'));
}

/** The package of the activity in front for that user, or null without one. */
export function frontPackage(dump: string, user: string): string | null {
  return new RegExp(` u${user} ([\\w.]+)/`).exec(topLines(dump).join('\n'))?.[1] ?? null;
}

/** The main process of the app for a user, in `ps -A -o PID,USER,NAME`: not the one of the sign-in nor of another user. */
export function mainPid(ps: string, user: string, app: string): string | null {
  for (const line of ps.split('\n')) {
    const [pid, owner, name] = line.trim().split(/\s+/);
    if (name === app && owner!.startsWith(`u${user}_`)) return pid!;
  }
  return null;
}

/**
 * An action inside a wait: done the first time and when `key` changes, and again for the same one only after `everyMs`
 * without the wait being over. Repeating it on every poll opens it twice when the first answer is only late.
 */
export function atMostEvery(everyMs: number, now: () => number = Date.now): (key: string, action: () => Promise<unknown>) => Promise<void> {
  let last: { key: string; at: number } | undefined;
  return async (key, action) => {
    if (last?.key === key && now() - last.at < everyMs) return;
    last = { key, at: now() };
    await action();
  };
}
