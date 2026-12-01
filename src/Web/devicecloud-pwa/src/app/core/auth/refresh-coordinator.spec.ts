import { FakeChannelHub, MemoryStorage, flush } from './auth-testing';
import { InProcessLockManager, RefreshCoordinator } from './refresh-coordinator';
import { AUTH_CONFIG_ID, DeviceCloudSecurityStorage } from './security-storage';

/** Simulates the token endpoint: each redemption rotates the refresh token; reusing an old one is a reuse. */
class FakeTokenEndpoint {
  redemptions = 0;
  reuseDetected = false;
  private current = 'rt-0';

  redeem(refreshToken: string | null): { accessToken: string; refreshToken: string } | null {
    if (refreshToken !== this.current) {
      this.reuseDetected = true;
      return null;
    }
    this.redemptions++;
    this.current = `rt-${this.redemptions}`;
    return { accessToken: `at-${this.redemptions}`, refreshToken: this.current };
  }
}

function writeSession(storage: DeviceCloudSecurityStorage, accessToken: string, refreshToken: string, expiresAt: number) {
  storage.write(
    AUTH_CONFIG_ID,
    JSON.stringify({
      authzData: accessToken,
      access_token_expires_at: expiresAt,
      authnResult: { id_token: 'id', refresh_token: refreshToken, access_token: accessToken },
    }),
  );
}

/** One tab: its storage and its coordinator; the refresh does what angular-auth-oidc-client does. */
function tab(local: MemoryStorage, hub: FakeChannelHub, locks: InProcessLockManager, endpoint: FakeTokenEndpoint) {
  const storage = new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel());
  const perform = vi.fn(async () => {
    const refreshToken = storage.refreshToken();
    await flush(5);
    const result = endpoint.redeem(refreshToken);
    if (!result) return false;
    writeSession(storage, result.accessToken, result.refreshToken, Date.now() + 900_000);
    return true;
  });
  return { storage, perform, coordinator: new RefreshCoordinator(storage, locks, perform, 2000, 30) };
}

/** A real mutex shared by the fake tabs, like `navigator.locks` across tabs. */
class SharedMutex extends InProcessLockManager {
  private tail: Promise<unknown> = Promise.resolve();

  override request<T>(_name: string, callback: () => Promise<T>): Promise<T> {
    const run = this.tail.then(callback, callback);
    this.tail = run.catch(() => undefined);
    return run;
  }
}

describe('RefreshCoordinator', () => {
  let local: MemoryStorage;
  let hub: FakeChannelHub;
  let endpoint: FakeTokenEndpoint;
  let locks: SharedMutex;

  beforeEach(() => {
    local = new MemoryStorage();
    hub = new FakeChannelHub();
    endpoint = new FakeTokenEndpoint();
    locks = new SharedMutex();
  });

  it('shares one refresh between concurrent calls of the same tab', async () => {
    const a = tab(local, hub, locks, endpoint);
    writeSession(a.storage, 'at-0', 'rt-0', Date.now() - 1000);

    const results = await Promise.all([a.coordinator.refresh(), a.coordinator.refresh(), a.coordinator.refresh()]);

    expect(results).toEqual([true, true, true]);
    expect(a.perform).toHaveBeenCalledTimes(1);
    expect(endpoint.redemptions).toBe(1);
  });

  it('redeems the refresh token only once when two tabs refresh at the same time', async () => {
    const a = tab(local, hub, locks, endpoint);
    const b = tab(local, hub, locks, endpoint);
    writeSession(a.storage, 'at-0', 'rt-0', Date.now() - 1000);
    await flush();

    const [resultA, resultB] = await Promise.all([a.coordinator.refresh(), b.coordinator.refresh()]);

    expect(resultA).toBe(true);
    expect(resultB).toBe(true);
    expect(endpoint.redemptions).toBe(1);
    expect(endpoint.reuseDetected).toBe(false);
    expect(b.storage.accessToken()?.value).toBe('at-1');
  });

  it('asks the other tabs before redeeming: localStorage may not show yet the refresh token they rotated', async () => {
    // Chromium propagates localStorage between tab processes asynchronously: the tab that gets the lock right after
    // another one refreshed can still read the old refresh token, and redeeming it again revokes the Session.
    const slowHub = new FakeChannelHub(20);
    const a = tab(local, slowHub, locks, endpoint);
    const b = tab(new MemoryStorage(), slowHub, locks, endpoint);
    writeSession(a.storage, 'at-0', 'rt-0', Date.now() - 1000);
    writeSession(b.storage, 'at-0', 'rt-0', Date.now() - 1000);

    await expect(a.coordinator.refresh()).resolves.toBe(true);
    await expect(b.coordinator.refresh()).resolves.toBe(true);

    expect(endpoint.redemptions).toBe(1);
    expect(endpoint.reuseDetected).toBe(false);
    expect(b.perform).not.toHaveBeenCalled();
    expect(b.storage.accessToken()?.value).toBe('at-1');
  });

  it('refreshes with the rotated token when the other tab did not share an access token', async () => {
    const a = tab(local, hub, locks, endpoint);
    writeSession(a.storage, 'at-0', 'rt-0', Date.now() - 1000);
    const lonely = new DeviceCloudSecurityStorage(local, new MemoryStorage(), { post: () => undefined, subscribe: () => undefined });
    const perform = vi.fn(async () => {
      const result = endpoint.redeem(lonely.refreshToken());
      if (!result) return false;
      writeSession(lonely, result.accessToken, result.refreshToken, Date.now() + 900_000);
      return true;
    });
    const coordinator = new RefreshCoordinator(lonely, locks, perform, 30, 30);

    const [resultA, resultLonely] = await Promise.all([a.coordinator.refresh(), coordinator.refresh()]);

    expect(resultA).toBe(true);
    expect(resultLonely).toBe(true);
    expect(endpoint.redemptions).toBe(2);
    expect(endpoint.reuseDetected).toBe(false);
  });

  it('does not refresh without a refresh token', async () => {
    const a = tab(local, hub, locks, endpoint);

    await expect(a.coordinator.refresh()).resolves.toBe(false);
    expect(a.perform).not.toHaveBeenCalled();
  });

  it('reports a failed refresh', async () => {
    const a = tab(local, hub, locks, endpoint);
    writeSession(a.storage, 'at-0', 'stolen', Date.now() - 1000);

    await expect(a.coordinator.refresh()).resolves.toBe(false);
  });

  it('reports a refresh that throws as failed', async () => {
    const storage = new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel());
    writeSession(storage, 'at-0', 'rt-0', Date.now() - 1000);
    const coordinator = new RefreshCoordinator(storage, locks, () => Promise.reject(new Error('network')));

    await expect(coordinator.refresh()).resolves.toBe(false);
  });
});
