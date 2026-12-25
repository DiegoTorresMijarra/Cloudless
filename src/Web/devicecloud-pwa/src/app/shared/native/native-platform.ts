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
    getDeviceStatus: () => Promise.reject(new Error('not implemented')),
    link: () => Promise.reject(new Error('not implemented')),
    unlink: () => Promise.reject(new Error('not implemented')),
    refreshJobs: () => Promise.reject(new Error('not implemented')),
    runNow: () => Promise.reject(new Error('not implemented')),
    stopRun: () => Promise.reject(new Error('not implemented')),
    addListener: notAvailable,
  },
};
