/** How long the plugin lets a Device name be. */
export const DEVICE_NAME_MAX = 60;

export function cleanDeviceName(text: string): string {
  return text.trim();
}

export function pluginDeviceName(text: string): string {
  return cleanDeviceName(text);
}
