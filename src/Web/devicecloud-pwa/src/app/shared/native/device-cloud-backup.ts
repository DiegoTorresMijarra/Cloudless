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
  addListener: (event, listener) => plugin.addListener(event, listener),
  checkForUpdate: () => plugin.checkForUpdate(),
  downloadUpdate: () => plugin.downloadUpdate(),
  installUpdate: () => plugin.installUpdate(),
};
