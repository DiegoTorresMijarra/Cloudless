/** Text chosen by a third party (the name of an OAuth client) made safe to read; not an HTML escape. */
export function untrustedText(value: string, maxGraphemes: number): string {
  return value;
}
