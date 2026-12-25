import { registerPlugin } from '@capacitor/core';
import { DeviceCloudBackup } from './bridge';

const plugin = registerPlugin<DeviceCloudBackup>('DeviceCloudBackup');

/**
 * The plugin of the Android app (app-android.md section 9). A plain object and not the proxy of Capacitor, which
 * answers a function to any property: Angular would take it for a promise or for a service with `ngOnDestroy`.
 */
export const deviceCloudBackup: DeviceCloudBackup = {
  getShellConfig: () => plugin.getShellConfig(),
  configureServer: (servers) => plugin.configureServer(servers),
  openAuthorization: (options) => plugin.openAuthorization(options),
  getDeviceStatus: () => Promise.reject(new Error('not implemented')),
  link: () => Promise.reject(new Error('not implemented')),
  unlink: () => Promise.reject(new Error('not implemented')),
  refreshJobs: () => Promise.reject(new Error('not implemented')),
  runNow: () => Promise.reject(new Error('not implemented')),
  stopRun: () => Promise.reject(new Error('not implemented')),
  addListener: ((event: never, listener: never) => plugin.addListener(event, listener)) as DeviceCloudBackup['addListener'],
};
