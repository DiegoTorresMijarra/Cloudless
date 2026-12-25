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
  getDeviceStatus: () => plugin.getDeviceStatus(),
  link: (options) => plugin.link(options),
  unlink: (options) => plugin.unlink(options),
  refreshJobs: () => plugin.refreshJobs(),
  runNow: (options) => plugin.runNow(options),
  stopRun: () => plugin.stopRun(),
  pickFolder: (options) => plugin.pickFolder(options),
  pickDocument: (options) => plugin.pickDocument(options),
  requestMediaAccess: () => plugin.requestMediaAccess(),
  getAllFilesAccess: () => plugin.getAllFilesAccess(),
  openAllFilesAccessSettings: () => plugin.openAllFilesAccessSettings(),
  requestBatteryExemption: () => plugin.requestBatteryExemption(),
  requestNotificationPermission: () => plugin.requestNotificationPermission(),
  openNotificationSettings: () => plugin.openNotificationSettings(),
  // The wrapper only forwards: the overloads of the contract give each event its type.
  addListener: ((event: never, listener: never) => plugin.addListener(event, listener)) as DeviceCloudBackup['addListener'],
  checkForUpdate: () => plugin.checkForUpdate(),
  downloadUpdate: () => plugin.downloadUpdate(),
  installUpdate: () => plugin.installUpdate(),
};
