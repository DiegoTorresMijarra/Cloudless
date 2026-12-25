import { deviceCloudBackup } from './device-cloud-backup';

const plugin = vi.hoisted(() => ({
  names: [] as string[],
  getShellConfig: vi.fn(async () => ({ configured: false, serverUrls: [], appVersion: '1.0.0', versionCode: 1 })),
  configureServer: vi.fn(async () => undefined),
  openAuthorization: vi.fn(async () => undefined),
  addListener: vi.fn(async () => ({ remove: async () => undefined })),
  checkForUpdate: vi.fn(async () => ({ installedVersion: '1.0.0', downloaded: false })),
  downloadUpdate: vi.fn(async () => ({ installedVersion: '1.0.0', downloaded: true })),
  installUpdate: vi.fn(async () => ({ installedVersion: '1.0.0', downloaded: true, failure: 'disk_full' })),
}));

vi.mock('@capacitor/core', () => ({
  registerPlugin: (name: string) => {
    plugin.names.push(name);
    return plugin;
  },
}));

describe('DeviceCloudBackup wrapper (issue 0244)', () => {
  it('forwards to the plugin DeviceCloudBackup', async () => {
    expect((await deviceCloudBackup.getShellConfig()).appVersion).toBe('1.0.0');
    await deviceCloudBackup.configureServer({ url: 'https://nas.local', altUrl: 'https://alt.example' });
    expect(plugin.configureServer).toHaveBeenCalledWith({ url: 'https://nas.local', altUrl: 'https://alt.example' });
    expect(plugin.names).toEqual(['DeviceCloudBackup']);
  });

  it('forwards the sign in and its event (issue 0245)', async () => {
    const listener = vi.fn();
    await deviceCloudBackup.addListener('authCallback', listener);
    await deviceCloudBackup.openAuthorization({ url: 'https://nas.local/connect/authorize?state=s' });
    expect(plugin.addListener).toHaveBeenCalledWith('authCallback', listener);
    expect(plugin.openAuthorization).toHaveBeenCalledWith({ url: 'https://nas.local/connect/authorize?state=s' });
  });

  it('forwards the update of the app (issue 0251)', async () => {
    expect(await deviceCloudBackup.checkForUpdate()).toEqual({ installedVersion: '1.0.0', downloaded: false });
    expect((await deviceCloudBackup.downloadUpdate()).downloaded).toBe(true);
    expect((await deviceCloudBackup.installUpdate()).failure).toBe('disk_full');
  });

  it('is a plain object: Angular must not find hooks or `then` on the plugin proxy', () => {
    expect(Object.getPrototypeOf(deviceCloudBackup)).toBe(Object.prototype);
    expect(Object.keys(deviceCloudBackup).sort()).toEqual([
      'addListener',
      'checkForUpdate',
      'configureServer',
      'downloadUpdate',
      'getShellConfig',
      'installUpdate',
      'openAuthorization',
    ]);
  });
});
