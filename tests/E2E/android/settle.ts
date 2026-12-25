import { until } from './adb';

export function mainWindow(_dump: string, _user: string, _app: string): string | null {
  return null;
}

export async function settled(what: string, read: () => Promise<string | null>, _quietMs: number, timeoutMs = 90_000): Promise<string> {
  return until(what, read, timeoutMs);
}
