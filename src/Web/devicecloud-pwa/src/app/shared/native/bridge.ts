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

/** Why the offered update could not be downloaded or installed (app-android.md section 11). */
export type UpdateFailure =
  | 'integrity'
  | 'signature'
  | 'package_name'
  | 'version_code'
  | 'min_sdk'
  | 'unreadable'
  | 'network'
  | 'disk_full';

export interface UpdateStatus {
  readonly installedVersion: string;
  /** The APK of `available` is on disk and was verified. */
  readonly downloaded: boolean;
  readonly available?: { readonly version: string; readonly sizeBytes: number };
  readonly failure?: UpdateFailure;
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
  /**
   * Asks the server for a newer version of the app. A failed download or verification resolves or rejects with the
   * same status: `disk_full` has no code and travels only in `failure`. Rejects with `bridge_unsupported` or `network`.
   */
  checkForUpdate(): Promise<UpdateStatus>;
  /** Downloads and verifies. Rejects with `update_hash_mismatch`, `update_signature_mismatch` or `network`. */
  downloadUpdate(): Promise<UpdateStatus>;
  /**
   * Asks for a native confirmation and opens the installer of the system; without a verified download it only
   * answers the status. Rejects with `cancelled_by_user`, `unknown_sources_not_allowed`,
   * `update_hash_mismatch` or `update_signature_mismatch`.
   */
  installUpdate(): Promise<UpdateStatus>;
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
