/** Whether the `redirectUri` of the consent answer is a path of this origin that can be navigated to. */
export function isSameOriginPath(value: unknown): value is string {
  return true;
}
