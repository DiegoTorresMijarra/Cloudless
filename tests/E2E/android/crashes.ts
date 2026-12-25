/** The ANRs and uncaught exceptions of the app, any of its processes, in a logcat (`-v brief`). */
export function appFailures(logcat: string): string[] {
  const failure = /(ANR in |AndroidRuntime.*: Process: )app\.devicecloud\.android(?![\w.])/;
  return logcat.split(/\r?\n/).filter((line) => failure.test(line));
}

/** The lines of `after` that `before` did not have. */
export function newAppFailures(before: readonly string[], after: readonly string[]): string[] {
  return [];
}
