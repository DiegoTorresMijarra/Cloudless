import { deviceCloudBackup } from './device-cloud-backup';

const plugin = vi.hoisted(() => ({
  names: [] as string[],
  getShellConfig: vi.fn(async () => ({ configured: false, serverUrls: [], appVersion: '1.0.0', versionCode: 1 })),
  configureServer: vi.fn(async () => undefined),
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

  it('is a plain object: Angular must not find hooks or `then` on the plugin proxy', () => {
    expect(Object.getPrototypeOf(deviceCloudBackup)).toBe(Object.prototype);
    expect(Object.keys(deviceCloudBackup).sort()).toEqual(['configureServer', 'getShellConfig']);
  });
});
