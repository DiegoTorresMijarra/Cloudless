/**
 * The bridge has no method for the model (app-android.md section 8.1), so the proposed name comes from the WebView's
 * user agent. A reduced user agent says `K` instead of the model.
 */
export function proposedDeviceName(userAgent: string): string {
  const model = /Android [\d.]+; ([^;)]+?)(?: Build\/[^;)]*)?[;)]/.exec(userAgent)?.[1].trim();
  return model && model !== 'K' ? model.slice(0, 60) : $localize`Mi móvil`;
}
