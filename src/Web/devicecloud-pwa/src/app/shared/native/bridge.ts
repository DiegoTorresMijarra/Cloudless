/**
 * Typed contract of the native bridge of the Android app (docs/modules/app-android.md section 9). No import of
 * Capacitor here: the browser bundle uses these types too.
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

export type CredentialState =
  | 'none'
  | 'link_pending_confirmation'
  | 'active'
  | 'relink_required'
  | 'link_outcome_unknown'
  | 'credential_unreadable'
  | 'protocol_unsupported'
  | 'credential_not_persisted';

/** What Android still has to grant so that a source can be read (app-android.md section 9). */
export type MissingPermission = 'media' | 'media_partial' | 'media_location' | 'all_files' | 'folder_access';

/** A folder or file chosen as a source: its `clientPath`, kept byte by byte, and a name to propose (section 4.2). */
export interface PickedDocument {
  readonly clientPath: string;
  readonly displayName: string;
}

export interface PickedFolder extends PickedDocument {
  readonly local: boolean;
}

export interface PickOptions {
  /** The `clientPath` of the source whose permission is asked again: only the same choice is accepted. */
  readonly regrantFor?: string;
}

export interface MediaAccessResult {
  /** Empty when the whole library can be copied. */
  readonly missingPermissions: readonly MissingPermission[];
  /** Android no longer shows its dialog: the permission is only given from the settings of the app. */
  readonly blocked: boolean;
}

export interface AllFilesAccess {
  readonly granted: boolean;
  /** Whether it can be offered at all: not on Android 10 without legacy storage. */
  readonly available: boolean;
}

export interface SourceStatus {
  readonly name: string;
  readonly kind?: string;
  readonly probe?: string;
  readonly access?: string;
  readonly missingPermissions: readonly MissingPermission[];
}

export interface RunStatus {
  readonly startedAt: string;
  readonly finishedAt?: string;
  readonly phase: string;
  readonly endReason?: string;
}

export interface JobStatus {
  readonly jobId: string;
  readonly name: string;
  readonly enabled: boolean;
  /** An estimate: Android decides when the work really runs. */
  readonly nextRunAt?: string;
  readonly lastRun?: RunStatus;
  readonly sources: readonly SourceStatus[];
}

export interface StatusNotice {
  readonly key: string;
  readonly severity: 'info' | 'warning' | 'error';
  readonly at: string;
  /** Only on a `quota_exceeded:{jobId}` notice, when the server said how much does not fit. */
  readonly missingBytes?: number;
}

/** `getDeviceStatus()`: never a token, a credential or a path of the device. */
export interface DeviceStatus {
  /** Absent while the app cannot read its credential yet (locked phone). */
  readonly credentialState?: CredentialState;
  readonly deviceId?: string;
  readonly deviceName?: string;
  readonly ownerUserName?: string;
  readonly ownerDisplayName?: string;
  readonly jobs: readonly JobStatus[];
  readonly notices: readonly StatusNotice[];
  readonly battery: { readonly optimizationExempt: boolean; readonly powerSaveOrIdle: boolean };
  readonly notificationsAllowed: boolean;
}

export type UnlinkMode = 'relink' | 'revoke' | 'local';

/** Event `runProgress`. */
export interface RunProgressEvent {
  readonly jobId: string;
  readonly phase: string;
  readonly files: number;
  readonly bytes: number;
}

export type ShellRoute = 'device-status' | 'job-runs' | 'pending-deletions' | 'relink' | 'update';

/** Event `navigate`: a route of the closed list of app-android.md section 3.5. */
export interface NavigateEvent {
  readonly route: ShellRoute;
  readonly params: { readonly jobId?: string; readonly runId?: string };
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
  /** Also answers when the bridge is disabled (`bridge_unsupported`). */
  getDeviceStatus(): Promise<DeviceStatus>;
  /**
   * Exchanges the code and then asks, natively, to confirm the owner account. Rejects with `not_configured`,
   * `invalid_grant`, `network`, `link_outcome_unknown`, `credential_not_persisted`, `cancelled_by_user` (another
   * dialog is open) or `link_rejected` (see `linkRejectionRevoked` and `linkRejectionExistingDevice`).
   * `relinkDeviceId` goes whenever the code is for a Device that already exists (relink or take-over, Q148.3).
   */
  link(options: {
    readonly code: string;
    readonly deviceName: string;
    readonly relinkDeviceId?: string;
  }): Promise<{ readonly deviceId: string }>;
  /** Native confirmation first. `relink` when no mode is given. */
  unlink(options?: { readonly mode?: UnlinkMode }): Promise<void>;
  refreshJobs(): Promise<void>;
  runNow(options?: { readonly jobId?: string }): Promise<void>;
  stopRun(): Promise<void>;
  /** The system picker of folders. Rejects with `cancelled_by_user`, `unsupported_provider` or `regrant_mismatch`. */
  pickFolder(options?: PickOptions): Promise<PickedFolder>;
  pickDocument(options?: PickOptions): Promise<PickedDocument>;
  requestMediaAccess(): Promise<MediaAccessResult>;
  getAllFilesAccess(): Promise<AllFilesAccess>;
  openAllFilesAccessSettings(): Promise<void>;
  /** Shows the system dialog, only from a button; resolves when it closes, whatever the answer (section 7.4). */
  requestBatteryExemption(): Promise<void>;
  requestNotificationPermission(): Promise<void>;
  openNotificationSettings(): Promise<void>;
  /** The event is retained until a listener takes it. */
  addListener(event: 'authCallback', listener: (event: AuthCallbackEvent) => void): Promise<ListenerHandle>;
  addListener(event: 'statusChanged', listener: () => void): Promise<ListenerHandle>;
  addListener(event: 'runProgress', listener: (event: RunProgressEvent) => void): Promise<ListenerHandle>;
  addListener(event: 'navigate', listener: (event: NavigateEvent) => void): Promise<ListenerHandle>;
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

/** The `data` of a rejected bridge call: `link` and `unlink` send it, and the update methods their `failure`. */
export function bridgeErrorData(
  error: unknown,
): {
  readonly revoked?: boolean;
  readonly existingDevice?: boolean;
  readonly credentialState?: CredentialState;
  readonly failure?: UpdateFailure;
} | null {
  const data = (error as { data?: unknown } | null)?.data;
  return typeof data === 'object' && data !== null ? data : null;
}

/**
 * After `link_rejected`: false when the server could not be told, so the Device is still there and has to be
 * revoked from the web; null when the error does not say.
 */
export function linkRejectionRevoked(error: unknown): boolean | null {
  const revoked = bridgeErrorData(error)?.revoked;
  return typeof revoked === 'boolean' ? revoked : null;
}

/** After `link_rejected`: whether the Device already existed, so it stays pending of relink; null when the error does not say. */
export function linkRejectionExistingDevice(error: unknown): boolean | null {
  const existing = bridgeErrorData(error)?.existingDevice;
  return typeof existing === 'boolean' ? existing : null;
}
