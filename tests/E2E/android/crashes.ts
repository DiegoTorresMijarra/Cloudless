/**
 * The ANRs, uncaught exceptions and native crashes of the app, any of its processes, in a logcat (`-v brief` or
 * `-v threadtime`). A native crash names the process in the tombstone (`>>> … <<<`) and, in `Fatal signal`, by the last
 * 15 characters of its name. The sandboxed processes of the WebView are not the app's.
 */
export function appFailures(logcat: string): string[] {
  const failures = [
    /(ANR in |AndroidRuntime.*: Process: )app\.devicecloud\.android(?![\w.])/,
    />>> app\.devicecloud\.android(:\w+)? <<</,
    /Fatal signal .*, pid \d+ \((cecloud\.android|ud\.android:auth|app\.devicecloud\.android(:\w+)?)\)/,
  ];
  return logcat.split(/\r?\n/).filter((line) => failures.some((failure) => failure.test(line)));
}

/** The lines of `after` that `before` did not have. */
export function newAppFailures(before: readonly string[], after: readonly string[]): string[] {
  const seen = new Set(before);
  return after.filter((line) => !seen.has(line));
}
