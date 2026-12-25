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
    // What `input text` types are credentials: it never reaches a message.
    const failure = error as { stdout?: Buffer; stderr?: Buffer; code?: unknown };
    // `am` and `pm` explain their failures on stdout.
    const output = [failure.stderr, failure.stdout].map((part) => part?.toString().trim().slice(0, 500)).filter(Boolean).join(' | ');
    const verb = args.slice(0, 3).join(' ').replace(/input text .*/s, 'input text ***');
    throw new Error(`adb ${verb} failed (${String(failure.code)}): ${output}`);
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
