import { DeviceCloudBackup } from './bridge';

export const deviceCloudBackup: DeviceCloudBackup = {
  getShellConfig: () => Promise.reject(new Error('not implemented')),
  configureServer: () => Promise.reject(new Error('not implemented')),
};
