import { NativePlatform } from './bridge';
import { deviceCloudBackup } from './device-cloud-backup';

/** The Android app (`runtime: 'capacitor'`); see `native-platform.ts`. */
export const NATIVE_PLATFORM: NativePlatform = { native: true, bridge: deviceCloudBackup };
