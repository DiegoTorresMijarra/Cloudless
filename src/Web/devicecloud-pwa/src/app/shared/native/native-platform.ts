import { NativePlatform } from './bridge';

const notAvailable = (): Promise<never> => Promise.reject(Object.assign(new Error('notAvailable'), { code: 'notAvailable' }));

/**
 * The browser (`runtime: 'browser'`): no bridge and no Capacitor in the bundle. `ng build --configuration android`
 * replaces this file with `native-platform.android.ts` (`runtime: 'capacitor'`).
 */
export const NATIVE_PLATFORM: NativePlatform = {
  native: false,
  bridge: {
    getShellConfig: notAvailable,
    configureServer: notAvailable,
    openAuthorization: notAvailable,
    getDeviceStatus: notAvailable,
    link: notAvailable,
    unlink: notAvailable,
    refreshJobs: notAvailable,
    runNow: notAvailable,
    stopRun: notAvailable,
    pickFolder: () => Promise.resolve(undefined as never),
    pickDocument: () => Promise.resolve(undefined as never),
    requestMediaAccess: () => Promise.resolve(undefined as never),
    getAllFilesAccess: () => Promise.resolve(undefined as never),
    openAllFilesAccessSettings: () => Promise.resolve(undefined as never),
    addListener: notAvailable,
    checkForUpdate: notAvailable,
    downloadUpdate: notAvailable,
    installUpdate: notAvailable,
  },
};
