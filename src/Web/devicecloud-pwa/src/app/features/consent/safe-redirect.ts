/**
 * Whether the browser may be sent to this address: only a path of our own origin. `//host` and `/\host` are other
 * origins, and browsers drop tabs and line breaks before reading an address, so any control character is refused.
 */
export function isSameOriginPath(value: unknown): value is string {
  return typeof value === 'string' && /^\/(?![/\\])/.test(value) && !/\p{Cc}/u.test(value);
}
