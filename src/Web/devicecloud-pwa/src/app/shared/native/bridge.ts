/**
 * Typed contract of the native bridge of the Android app (docs/modules/app-android.md section 9). No import of
 * Capacitor here: the browser bundle uses these types too. Only the methods the PWA calls today.
 */
export interface ShellConfig {
  readonly configured: boolean;
  /** Main server URL first, then the alternative one. */
  readonly serverUrls: readonly string[];
  readonly appVersion: string;
  readonly versionCode: number;
}

export interface ServerUrls {
  readonly url: string;
  readonly altUrl?: string;
}

export interface DeviceCloudBackup {
  getShellConfig(): Promise<ShellConfig>;
  /** The app asks for a native confirmation before saving; then the PWA is loaded again. */
  configureServer(servers: ServerUrls): Promise<void>;
}

export interface NativePlatform {
  readonly native: boolean;
  readonly bridge: DeviceCloudBackup;
}

/** The stable `code` of a rejected bridge call, or null when it carries none. */
export function bridgeErrorCode(error: unknown): string | null {
  const code = (error as { code?: unknown } | null)?.code;
  return typeof code === 'string' ? code : null;
}
