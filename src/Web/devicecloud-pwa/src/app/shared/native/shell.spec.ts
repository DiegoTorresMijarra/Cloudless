import { DeviceCloudBackup, NativePlatform, ShellConfig } from './bridge';
import { NATIVE_PLATFORM } from './native-platform';
import { BROWSER_SHELL, readShell } from './shell';

const config = (over: Partial<ShellConfig> = {}): ShellConfig => ({
  configured: true,
  serverUrls: ['https://nas.local:8443'],
  appVersion: '1.2.0',
  versionCode: 12,
  ...over,
});

function android(getShellConfig: DeviceCloudBackup['getShellConfig']): NativePlatform {
  return {
    native: true,
    bridge: {
      ...NATIVE_PLATFORM.bridge,
      getShellConfig,
      configureServer: () => Promise.resolve(),
      openAuthorization: () => Promise.resolve(),
      addListener: () => Promise.resolve({ remove: () => Promise.resolve() }),
      checkForUpdate: () => Promise.reject(new Error('unused')),
      downloadUpdate: () => Promise.reject(new Error('unused')),
      installUpdate: () => Promise.reject(new Error('unused')),
    },
  };
}

describe('shell configuration read before the start (issue 0244)', () => {
  it('in the browser changes nothing and does not call the bridge', async () => {
    const bridge = { ...NATIVE_PLATFORM.bridge, getShellConfig: vi.fn() };
    expect(await readShell({ native: false, bridge })).toEqual(BROWSER_SHELL);
    expect(bridge.getShellConfig).not.toHaveBeenCalled();
  });

  it('the browser wrapper answers notAvailable', async () => {
    expect(NATIVE_PLATFORM.native).toBe(false);
    await expect(NATIVE_PLATFORM.bridge.getShellConfig()).rejects.toMatchObject({ code: 'notAvailable' });
    await expect(NATIVE_PLATFORM.bridge.configureServer({ url: 'https://nas.local' })).rejects.toMatchObject({ code: 'notAvailable' });
  });

  it('takes the server of the app as API base URL, without trailing slashes', async () => {
    const shell = await readShell(android(async () => config({ serverUrls: ['https://nas.local:8443/'] })), async () => true);
    expect(shell).toEqual({
      native: true,
      apiBaseUrl: 'https://nas.local:8443',
      serverUrls: ['https://nas.local:8443'],
      appVersion: '1.2.0',
      configured: true,
      failure: null,
    });
  });

  it.each([
    ['both answer', ['https://a.lan', 'https://b.example'], 'https://a.lan'],
    ['only the alternative answers', ['https://b.example'], 'https://b.example'],
    ['neither answers', [], 'https://a.lan'],
  ])('chooses the server that answered at the start: %s', async (_case, up, expected) => {
    const shell = await readShell(
      android(async () => config({ serverUrls: ['https://a.lan', 'https://b.example'] })),
      async (url) => up.includes(url),
    );
    expect(shell.apiBaseUrl).toBe(expected);
  });

  describe('with slow probes', () => {
    const two = android(async () => config({ serverUrls: ['https://a.lan', 'https://b.example'] }));
    const never = new Promise<boolean>(() => undefined);
    const macrotask = () => new Promise((resolve) => setTimeout(resolve));

    it('does not wait for the alternative once the main one has answered', async () => {
      let chosen: string | undefined;
      void readShell(two, async (url) => (url === 'https://a.lan' ? true : never)).then((shell) => (chosen = shell.apiBaseUrl));
      await macrotask();
      expect(chosen).toBe('https://a.lan');
    });

    it('waits for the main one even if the alternative answered before', async () => {
      let answer!: (up: boolean) => void;
      let chosen: string | undefined;
      const main = new Promise<boolean>((resolve) => (answer = resolve));
      void readShell(two, (url) => (url === 'https://a.lan' ? main : Promise.resolve(true))).then((shell) => (chosen = shell.apiBaseUrl));
      await macrotask();
      expect(chosen).toBeUndefined();
      answer(false);
      await macrotask();
      expect(chosen).toBe('https://b.example');
    });
  });

  it('knows that no server is configured', async () => {
    const shell = await readShell(android(async () => config({ configured: false, serverUrls: [] })), async () => true);
    expect(shell).toMatchObject({ native: true, configured: false, apiBaseUrl: '', failure: null });
  });

  it.each([
    [Object.assign(new Error('x'), { code: 'bridge_unsupported' }), 'bridge_unsupported'],
    [new Error('boom'), 'unknown'],
  ])('keeps the failure of getShellConfig instead of rejecting', async (error, failure) => {
    const shell = await readShell(android(() => Promise.reject(error)), async () => true);
    expect(shell).toMatchObject({ native: true, failure, apiBaseUrl: '' });
  });
});
