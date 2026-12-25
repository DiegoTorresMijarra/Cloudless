import { bridgeErrorData, linkRejectionRevoked } from './bridge';
import { deviceCloudBackup } from './device-cloud-backup';
import { NATIVE_PLATFORM } from './native-platform';

const plugin = vi.hoisted(() => ({
  names: [] as string[],
  getShellConfig: vi.fn(async () => ({ configured: false, serverUrls: [], appVersion: '1.0.0', versionCode: 1 })),
  configureServer: vi.fn(async () => undefined),
  openAuthorization: vi.fn(async () => undefined),
  getDeviceStatus: vi.fn(async () => ({ jobs: [] })),
  link: vi.fn(async () => ({ deviceId: 'device-1' })),
  unlink: vi.fn(async () => undefined),
  refreshJobs: vi.fn(async () => undefined),
  runNow: vi.fn(async () => undefined),
  stopRun: vi.fn(async () => undefined),
  pickFolder: vi.fn(async () => ({ clientPath: '/storage/emulated/0/DCIM', displayName: 'DCIM', local: true })),
  pickDocument: vi.fn(async () => ({ clientPath: 'content://doc', displayName: 'informe.pdf' })),
  requestMediaAccess: vi.fn(async () => ({ missingPermissions: ['media'], blocked: true })),
  getAllFilesAccess: vi.fn(async () => ({ granted: false, available: true })),
  openAllFilesAccessSettings: vi.fn(async () => undefined),
  requestBatteryExemption: vi.fn(async () => undefined),
  requestNotificationPermission: vi.fn(async () => undefined),
  openNotificationSettings: vi.fn(async () => undefined),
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

  it('forwards the requests for battery and notifications (issue 0249)', async () => {
    await deviceCloudBackup.requestBatteryExemption();
    await deviceCloudBackup.requestNotificationPermission();
    await deviceCloudBackup.openNotificationSettings();
    expect(plugin.requestBatteryExemption).toHaveBeenCalledTimes(1);
    expect(plugin.requestNotificationPermission).toHaveBeenCalledTimes(1);
    expect(plugin.openNotificationSettings).toHaveBeenCalledTimes(1);
  });

  it('forwards the update of the app (issue 0251)', async () => {
    expect(await deviceCloudBackup.checkForUpdate()).toEqual({ installedVersion: '1.0.0', downloaded: false });
    expect((await deviceCloudBackup.downloadUpdate()).downloaded).toBe(true);
    expect((await deviceCloudBackup.installUpdate()).failure).toBe('disk_full');
  });

  it('forwards the engine methods (issue 0246)', async () => {
    expect((await deviceCloudBackup.getDeviceStatus()).jobs).toEqual([]);
    expect(await deviceCloudBackup.link({ code: 'code-1', deviceName: 'Pixel' })).toEqual({ deviceId: 'device-1' });
    await deviceCloudBackup.unlink({ mode: 'revoke' });
    await deviceCloudBackup.refreshJobs();
    await deviceCloudBackup.runNow({ jobId: 'job-1' });
    await deviceCloudBackup.stopRun();
    expect(plugin.link).toHaveBeenCalledWith({ code: 'code-1', deviceName: 'Pixel' });
    expect(plugin.unlink).toHaveBeenCalledWith({ mode: 'revoke' });
    expect(plugin.refreshJobs).toHaveBeenCalled();
    expect(plugin.runNow).toHaveBeenCalledWith({ jobId: 'job-1' });
    expect(plugin.stopRun).toHaveBeenCalled();
  });

  it('forwards the choice of the sources (issue 0248)', async () => {
    expect((await deviceCloudBackup.pickFolder({ regrantFor: 'content://tree' })).local).toBe(true);
    expect((await deviceCloudBackup.pickDocument()).displayName).toBe('informe.pdf');
    expect((await deviceCloudBackup.requestMediaAccess()).blocked).toBe(true);
    expect((await deviceCloudBackup.getAllFilesAccess()).available).toBe(true);
    await deviceCloudBackup.openAllFilesAccessSettings();
    expect(plugin.pickFolder).toHaveBeenCalledWith({ regrantFor: 'content://tree' });
    expect(plugin.pickDocument).toHaveBeenCalledWith(undefined);
    expect(plugin.openAllFilesAccessSettings).toHaveBeenCalled();
  });

  it('is a plain object: Angular must not find hooks or `then` on the plugin proxy', () => {
    expect(Object.getPrototypeOf(deviceCloudBackup)).toBe(Object.prototype);
    expect(Object.keys(deviceCloudBackup).sort()).toEqual([
      'addListener',
      'checkForUpdate',
      'configureServer',
      'downloadUpdate',
      'getAllFilesAccess',
      'getDeviceStatus',
      'getShellConfig',
      'installUpdate',
      'link',
      'openAllFilesAccessSettings',
      'openAuthorization',
      'openNotificationSettings',
      'pickDocument',
      'pickFolder',
      'refreshJobs',
      'requestBatteryExemption',
      'requestMediaAccess',
      'requestNotificationPermission',
      'runNow',
      'stopRun',
      'unlink',
    ]);
  });
});

describe('the bridge in the browser (issue 0246)', () => {
  it.each(['getDeviceStatus', 'link', 'unlink', 'refreshJobs', 'runNow', 'stopRun', 'checkForUpdate', 'downloadUpdate', 'installUpdate', 'pickFolder', 'pickDocument', 'requestMediaAccess', 'getAllFilesAccess', 'openAllFilesAccessSettings'] as const)('answers notAvailable to %s', async (method) => {
    const call = NATIVE_PLATFORM.bridge[method] as (options: unknown) => Promise<unknown>;
    await expect(call({})).rejects.toMatchObject({ code: 'notAvailable' });
  });
});

describe('the data of a rejected call (issue 0246)', () => {
  it('tells whether a rejected link was revoked in the server', () => {
    expect(linkRejectionRevoked({ code: 'link_rejected', data: { revoked: false } })).toBe(false);
    expect(linkRejectionRevoked({ code: 'link_rejected', data: { revoked: true } })).toBe(true);
    expect(linkRejectionRevoked({ code: 'network' })).toBeNull();
    expect(bridgeErrorData({ data: { credentialState: 'relink_required' } })).toEqual({ credentialState: 'relink_required' });
  });
});
