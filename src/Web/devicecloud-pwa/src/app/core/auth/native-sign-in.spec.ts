import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { OidcSecurityService } from 'angular-auth-oidc-client';
import { of, throwError } from 'rxjs';
import { AuthCallbackEvent, DeviceCloudBackup } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { NATIVE_REDIRECT_URI } from './auth-config';
import { AuthService } from './auth.service';
import { MemoryStorage } from './auth-testing';
import { NativeSignIn } from './native-sign-in';
import { AUTH_CONFIG_ID, DeviceCloudSecurityStorage } from './security-storage';

const ISSUER = 'https://nas.local:8443/';
const AUTHORIZE = 'https://nas.local:8443/connect/authorize?client_id=devicecloud-android&state=S1';
const callback = (query: string) => `${NATIVE_REDIRECT_URI}?${query}`;
const GOOD = callback(`code=abc&state=S1&iss=${encodeURIComponent(ISSUER)}`);

describe('NativeSignIn: the authCallback of the sign-in screen (issue 0245)', () => {
  let listeners: ((event: AuthCallbackEvent) => void)[];
  let retained: string[];
  let bridge: { openAuthorization: ReturnType<typeof vi.fn>; addListener: ReturnType<typeof vi.fn> };
  let oidc: { preloadAuthWellKnownDocument: ReturnType<typeof vi.fn>; getAuthorizeUrl: ReturnType<typeof vi.fn> };
  let auth: { completeCallback: ReturnType<typeof vi.fn> };
  let session: MemoryStorage;
  let signIn: NativeSignIn;

  const emit = (url: string) => [...listeners].forEach((listener) => listener({ url }));
  /** The plugin emits the event and then resolves the call. */
  const redirectsTo = (...urls: string[]) =>
    bridge.openAuthorization.mockImplementation(async () => urls.forEach(emit));
  const rejectsWith = (code: string) =>
    bridge.openAuthorization.mockImplementation(async () => Promise.reject(Object.assign(new Error(code), { code })));
  const pkceRequest = () => session.getItem(`dc.auth.${AUTH_CONFIG_ID}`);

  beforeEach(() => {
    listeners = [];
    retained = [];
    session = new MemoryStorage();
    const storage = new DeviceCloudSecurityStorage(new MemoryStorage(), session, { post: () => undefined, subscribe: () => undefined });
    bridge = {
      openAuthorization: vi.fn(async () => undefined),
      addListener: vi.fn(async (_name: string, listener: (event: AuthCallbackEvent) => void) => {
        listeners.push(listener);
        retained.splice(0).forEach((url) => listener({ url }));
        return { remove: async () => void listeners.splice(listeners.indexOf(listener), 1) };
      }),
    };
    oidc = {
      preloadAuthWellKnownDocument: vi.fn(() => of({ issuer: ISSUER })),
      getAuthorizeUrl: vi.fn(() => {
        storage.write(AUTH_CONFIG_ID, JSON.stringify({ codeVerifier: 'verifier', authStateControl: 'S1', authNonce: 'n' }));
        return of(AUTHORIZE);
      }),
    };
    auth = { completeCallback: vi.fn(async () => '/files') };
    TestBed.configureTestingModule({
      providers: [
        { provide: DEVICE_CLOUD_BACKUP, useValue: bridge as unknown as DeviceCloudBackup },
        { provide: OidcSecurityService, useValue: oidc },
        { provide: AuthService, useValue: auth },
        { provide: DeviceCloudSecurityStorage, useValue: storage },
      ],
    });
    signIn = TestBed.inject(NativeSignIn);
  });

  it('listens for nothing until the user signs in', () => {
    expect(bridge.addListener).not.toHaveBeenCalled();
  });

  it('listens, opens the sign-in screen with the authorization URL and exchanges the callback', async () => {
    redirectsTo(GOOD);
    expect(await signIn.signIn()).toEqual({ outcome: 'signed_in', target: '/files' });
    expect(bridge.openAuthorization).toHaveBeenCalledWith({ url: AUTHORIZE });
    expect(bridge.addListener.mock.invocationCallOrder[0]).toBeLessThan(bridge.openAuthorization.mock.invocationCallOrder[0]);
    expect(auth.completeCallback).toHaveBeenCalledExactlyOnceWith(GOOD);
    expect(listeners).toEqual([]);
  });

  it('accepts a callback without iss', async () => {
    redirectsTo(callback('code=abc&state=S1'));
    expect((await signIn.signIn()).outcome).toBe('signed_in');
  });

  it.each([
    ['another state', callback('code=abc&state=other')],
    ['no state', callback('code=abc')],
    ['another issuer', callback('code=abc&state=S1&iss=https%3A%2F%2Fevil.example%2F')],
    ['another path', `${NATIVE_REDIRECT_URI}/x?code=abc&state=S1`],
    ['another port', 'https://app.devicecloud.invalid:444/oauth/callback?code=abc&state=S1'],
    ['an error answer', callback('error=access_denied&state=S1')],
    ['no code', callback('state=S1')],
    ['not a URL', 'nonsense'],
  ])('never exchanges a callback with %s', async (_case, url) => {
    redirectsTo(url);
    expect(await signIn.signIn()).toEqual({
      outcome: 'failed',
      message: { text: 'No se pudo iniciar sesión. Vuelve a intentarlo', details: [] },
    });
    expect(auth.completeCallback).not.toHaveBeenCalled();
    expect(pkceRequest()).toBeNull();
    expect(listeners).toEqual([]);
  });

  it('takes only the first callback: repeated and late ones are discarded', async () => {
    redirectsTo(GOOD, GOOD);
    await signIn.signIn();
    emit(GOOD);
    expect(auth.completeCallback).toHaveBeenCalledTimes(1);
  });

  it('discards a callback retained from an earlier attempt and takes the new one', async () => {
    retained.push(callback('code=old&state=OLD'));
    redirectsTo(GOOD);
    expect((await signIn.signIn()).outcome).toBe('signed_in');
    expect(auth.completeCallback).toHaveBeenCalledExactlyOnceWith(GOOD);
  });

  it('cancelling is not an error and leaves no authorization request behind', async () => {
    rejectsWith('cancelled_by_user');
    expect(await signIn.signIn()).toEqual({ outcome: 'cancelled' });
    expect(pkceRequest()).toBeNull();
    expect(listeners).toEqual([]);
    redirectsTo(GOOD);
    expect((await signIn.signIn()).outcome).toBe('signed_in');
  });

  it.each([
    ['not_configured', 'Configura primero la dirección del servidor'],
    ['invalid_server_url', 'No se pudo abrir el inicio de sesión: la dirección del servidor no es válida'],
    ['bridge_unsupported', 'Actualiza «Android System WebView» (o Chrome) en este dispositivo y vuelve a abrir la app.'],
    ['something_else', 'No se pudo iniciar sesión. Vuelve a intentarlo'],
  ])('tells why the screen could not open: %s', async (code, text) => {
    rejectsWith(code);
    expect(await signIn.signIn()).toEqual({ outcome: 'failed', message: { text, details: [] } });
  });

  it('says that the server cannot be reached, without opening anything', async () => {
    oidc.preloadAuthWellKnownDocument.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    expect(await signIn.signIn()).toEqual({ outcome: 'failed', message: { text: 'No se puede conectar con el servidor', details: [] } });
    expect(bridge.openAuthorization).not.toHaveBeenCalled();
  });

  it('a failed exchange is a failed sign in', async () => {
    redirectsTo(GOOD);
    auth.completeCallback.mockResolvedValue(null);
    expect((await signIn.signIn()).outcome).toBe('failed');
  });

  it('does not stack a second sign in on a pending one', async () => {
    let close!: () => void;
    bridge.openAuthorization.mockImplementation(() => new Promise<void>((resolve) => (close = () => (emit(GOOD), resolve()))));
    const first = signIn.signIn();
    expect(await signIn.signIn()).toEqual({ outcome: 'cancelled' });
    await vi.waitFor(() => expect(bridge.openAuthorization).toHaveBeenCalled());
    close();
    expect((await first).outcome).toBe('signed_in');
    expect(bridge.openAuthorization).toHaveBeenCalledTimes(1);
  });
});
