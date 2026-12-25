import { execFile } from 'node:child_process';
import { promisify } from 'node:util';

/** The emulator under test, through adb. */
const run = promisify(execFile);

export const appId = 'app.devicecloud.android';

export function serial(): string {
  const value = process.env.ANDROID_SERIAL ?? '';
  // The specs delete the media of the device: never on a real one.
  if (!value.startsWith('emulator-')) throw new Error(`ANDROID_SERIAL must be an emulator, got '${value}'`);
  return value;
}

export async function adb(...args: string[]): Promise<Buffer> {
  try {
    const { stdout } = await run('adb', ['-s', serial(), ...args], { encoding: 'buffer', maxBuffer: 64 * 1024 * 1024, timeout: 120_000 });
    return stdout;
  } catch (error) {
    // Only the verb: the arguments of `input text` are credentials.
    const failure = error as { stderr?: Buffer; code?: unknown };
    throw new Error(`adb ${args.slice(0, 3).join(' ')} failed (${String(failure.code)}): ${failure.stderr?.toString().slice(0, 500) ?? ''}`);
  }
}

export async function shell(command: string): Promise<string> {
  return (await adb('shell', command)).toString().trim();
}

/** Polls until `probe` answers something truthy; the last error or `what` explain the timeout. */
export async function until<T>(what: string, probe: () => Promise<T | false | null | undefined>, timeoutMs = 60_000): Promise<T> {
  const deadline = Date.now() + timeoutMs;
  let last: unknown;
  for (;;) {
    try {
      const value = await probe();
      if (value) return value;
    } catch (error) {
      last = error;
    }
    if (Date.now() > deadline) throw new Error(`timed out waiting for ${what}${last ? `: ${String(last)}` : ''}`);
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
}
