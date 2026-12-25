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

/** Event `authCallback`: the redirect the sign-in screen captured. */
export interface AuthCallbackEvent {
  readonly url: string;
}

export interface ListenerHandle {
  remove(): Promise<void>;
}

export interface DeviceCloudBackup {
  getShellConfig(): Promise<ShellConfig>;
  /** The app asks for a native confirmation before saving; then the PWA is loaded again. */
  configureServer(servers: ServerUrls): Promise<void>;
  /**
   * Opens the isolated sign-in screen; resolves once the redirect is captured, after `authCallback` was emitted.
   * Rejects with `bridge_unsupported`, `not_configured`, `invalid_server_url` or `cancelled_by_user`.
   */
  openAuthorization(options: { readonly url: string }): Promise<void>;
  /** The event is retained until a listener takes it. */
  addListener(event: 'authCallback', listener: (event: AuthCallbackEvent) => void): Promise<ListenerHandle>;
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
