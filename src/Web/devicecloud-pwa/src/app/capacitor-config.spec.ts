/** Settings of the Android app that live in the PWA (app-android.md sections 3.1 and 3.5). */
async function json(path: string): Promise<any> {
  // Variable specifier: the unit-test bundle targets the browser, the tests run on Node.
  const name = 'node:fs';
  const fs = await import(/* @vite-ignore */ name);
  return JSON.parse(fs.readFileSync(path, 'utf8'));
}

describe('capacitor.config.json', () => {
  it('serves the bundle from https://localhost and allows no other navigation', async () => {
    const config = await json('capacitor.config.json');

    expect(config.appId).toBe('app.devicecloud.android');
    expect(config.server).toEqual({ androidScheme: 'https', hostname: 'localhost' });
  });

  it('disables CapacitorHttp, CapacitorCookies and the legacy bridge', async () => {
    const config = await json('capacitor.config.json');

    expect(config.plugins).toEqual({ CapacitorHttp: { disabled: true }, CapacitorCookies: { disabled: true } });
    expect(config.android).toEqual({ useLegacyBridge: false, resolveServiceWorkerRequests: false });
  });

  it('copies the android build, which has no service worker', async () => {
    const config = await json('capacitor.config.json');
    const build = (await json('angular.json')).projects['devicecloud-pwa'].architect.build;
    const android = build.configurations.android;

    expect(android).toBeDefined();
    expect(android.serviceWorker).toBeUndefined();
    expect(build.options.serviceWorker).toBeUndefined();
    expect(config.webDir).toBe(`${android.outputPath}/browser`);
    expect(android.outputPath).not.toBe(build.options.outputPath);
  });
});
