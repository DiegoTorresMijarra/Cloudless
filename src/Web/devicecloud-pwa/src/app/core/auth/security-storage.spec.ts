import { TestBed } from '@angular/core/testing';
import { BROWSER_SHELL, SHELL } from '../../shared/native/shell';
import { FakeChannelHub, MemoryStorage, flush } from './auth-testing';
import { AUTH_CONFIG_ID, DeviceCloudSecurityStorage } from './security-storage';

const future = () => Date.now() + 10 * 60_000;

function blob(accessToken: string, refreshToken: string, extra: Record<string, unknown> = {}) {
  return {
    authzData: accessToken,
    access_token_expires_at: future(),
    authnResult: { id_token: 'id-1', refresh_token: refreshToken, access_token: accessToken, expires_in: 900 },
    codeVerifier: 'verifier-1',
    authStateControl: 'state-1',
    authWellKnownEndPoints: { issuer: 'https://cloud.example' },
    ...extra,
  };
}

describe('DeviceCloudSecurityStorage', () => {
  let local: MemoryStorage;
  let hub: FakeChannelHub;
  let tabA: DeviceCloudSecurityStorage;
  let tabB: DeviceCloudSecurityStorage;
  let sessionA: MemoryStorage;
  let sessionB: MemoryStorage;

  beforeEach(() => {
    local = new MemoryStorage();
    hub = new FakeChannelHub();
    sessionA = new MemoryStorage();
    sessionB = new MemoryStorage();
    tabA = new DeviceCloudSecurityStorage(local, sessionA, hub.channel());
    tabB = new DeviceCloudSecurityStorage(local, sessionB, hub.channel());
  });

  it('reads back what it wrote', () => {
    const value = blob('at-1', 'rt-1');
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(value));
    expect(JSON.parse(tabA.read(AUTH_CONFIG_ID)!)).toEqual(value);
  });

  it('never writes the access token to localStorage or sessionStorage', () => {
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(blob('secret-access-token', 'rt-1')));
    expect(local.dump()).not.toContain('secret-access-token');
    expect(sessionA.dump()).not.toContain('secret-access-token');
    expect(tabA.accessToken()?.value).toBe('secret-access-token');
  });

  it('keeps the PKCE flow keys in the tab and shares the refresh and id tokens', () => {
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(blob('at-1', 'rt-1')));
    expect(sessionA.dump()).toContain('verifier-1');
    expect(local.dump()).not.toContain('verifier-1');

    const seenByB = JSON.parse(tabB.read(AUTH_CONFIG_ID)!);
    expect(seenByB.authnResult.refresh_token).toBe('rt-1');
    expect(seenByB.authnResult.id_token).toBe('id-1');
    expect(seenByB.authnResult.access_token).toBeUndefined();
    expect(seenByB.authzData).toBeUndefined();
    expect(seenByB.codeVerifier).toBeUndefined();
    expect(tabB.refreshToken()).toBe('rt-1');
  });

  it('shares a new access token with the other tabs', async () => {
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(blob('at-2', 'rt-2')));
    await flush();
    expect(tabB.accessToken()?.value).toBe('at-2');
    const seenByB = JSON.parse(tabB.read(AUTH_CONFIG_ID)!);
    expect(seenByB.authzData).toBe('at-2');
    expect(seenByB.authnResult.access_token).toBe('at-2');
    expect(seenByB.access_token_expires_at).toBeGreaterThan(Date.now());
  });

  it('lets a waiting tab know when another tab shares a token', async () => {
    const waiting = tabB.waitForAccessToken(null, 1000);
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(blob('at-3', 'rt-3')));
    await expect(waiting).resolves.toBe(true);
  });

  it('gives up waiting after the timeout', async () => {
    await expect(tabB.waitForAccessToken(null, 20)).resolves.toBe(false);
  });

  it('answers a new tab that asks for the current access token', async () => {
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(blob('at-4', 'rt-4')));
    await flush();
    const tabC = new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel());
    await expect(tabC.requestTokenFromOtherTabs(200)).resolves.toBe(true);
    expect(tabC.accessToken()?.value).toBe('at-4');
  });

  it('does not share an expired access token', async () => {
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(blob('old', 'rt-5', { access_token_expires_at: Date.now() - 1000 })));
    const tabC = new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel());
    await expect(tabC.requestTokenFromOtherTabs(50)).resolves.toBe(false);
    expect(tabC.accessToken()).toBeNull();
  });

  it('removes everything on clear', () => {
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(blob('at-6', 'rt-6')));
    tabA.remove(AUTH_CONFIG_ID);
    expect(tabA.read(AUTH_CONFIG_ID)).toBeNull();
    expect(tabA.accessToken()).toBeNull();
    expect(tabA.refreshToken()).toBeNull();
    expect(local.length).toBe(0);
    expect(sessionA.length).toBe(0);
  });

  it('signs out the other tabs', async () => {
    tabA.write(AUTH_CONFIG_ID, JSON.stringify(blob('at-7', 'rt-7')));
    await flush();
    const signedOut = vi.fn();
    tabB.onSignedOut(signedOut);
    tabA.announceSignOut();
    await flush();
    expect(signedOut).toHaveBeenCalledTimes(1);
    expect(tabB.accessToken()).toBeNull();
  });
});

describe('DeviceCloudSecurityStorage · the Session belongs to one server (issue 0245)', () => {
  const HOME = 'https://nas.local:8443';
  const AWAY = 'https://away.example';
  const OTHER = 'https://other.example';
  let local: MemoryStorage;
  let hub: FakeChannelHub;

  const storage = (current: string | null, configured = [HOME, AWAY]) =>
    new DeviceCloudSecurityStorage(local, new MemoryStorage(), hub.channel(), current ? { current, configured } : null);

  beforeEach(() => {
    local = new MemoryStorage();
    hub = new FakeChannelHub();
  });

  const signIn = (current: string | null) => storage(current).write(AUTH_CONFIG_ID, JSON.stringify(blob('at-1', 'rt-home')));

  it('drops, without sending anything, the Session of a server that is no longer configured', () => {
    signIn(HOME);
    const posted: unknown[] = [];
    hub.channel().subscribe((message) => posted.push(message));

    const next = storage(OTHER, [OTHER]);

    expect(next.refreshToken()).toBeNull();
    expect(local.dump()).not.toContain('rt-home');
    expect(posted).toEqual([]);
  });

  it('keeps it when the app now uses the alternative address of the same server', () => {
    signIn(HOME);
    expect(storage(AWAY).refreshToken()).toBe('rt-home');
  });

  it('keeps it when the address it was issued at is removed after noting another one of the same server', () => {
    signIn(HOME);
    storage(HOME).moveTo(AWAY);
    expect(storage(AWAY, [AWAY]).refreshToken()).toBe('rt-home');
  });

  it('drops in the app a Session stored without its server', () => {
    signIn(null);
    expect(storage(HOME).refreshToken()).toBeNull();
  });

  it('keeps in the browser a Session stored without its server', () => {
    signIn(null);
    expect(storage(null).refreshToken()).toBe('rt-home');
  });

  it('knows the server of the app from the shell', () => {
    window.localStorage.setItem('dc.auth.dc', JSON.stringify({ authnResult: { refresh_token: 'rt-home' } }));
    window.localStorage.setItem('dc.auth.server', HOME);
    TestBed.configureTestingModule({
      providers: [{ provide: SHELL, useValue: { ...BROWSER_SHELL, native: true, apiBaseUrl: OTHER, serverUrls: [OTHER] } }],
    });
    try {
      expect(TestBed.inject(DeviceCloudSecurityStorage).refreshToken()).toBeNull();
    } finally {
      window.localStorage.clear();
    }
  });
});
