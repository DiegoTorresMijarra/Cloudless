import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { DeviceCloudSecurityStorage } from '../../core/auth/security-storage';
import { BROWSER_LOCATION } from '../../core/browser';
import { DeviceCloudBackup } from '../../shared/native/bridge';
import { BROWSER_SHELL, DEVICE_CLOUD_BACKUP, SHELL } from '../../shared/native/shell';
import { settle, submit, text, type } from '../form-testing';
import { ServerPage } from './server-page';
import { ShellError } from './shell-error';

describe('«Conectar con tu servidor» (issue 0244)', () => {
  let bridge: { [K in keyof DeviceCloudBackup]: ReturnType<typeof vi.fn> };
  let location: { assign: ReturnType<typeof vi.fn>; reload: ReturnType<typeof vi.fn> };
  let session: { clear: ReturnType<typeof vi.fn>; moveTo: ReturnType<typeof vi.fn> };

  async function render(serverUrls: string[] = [], signedIn = false) {
    bridge = {
      getShellConfig: vi.fn(),
      configureServer: vi.fn(async () => undefined),
      openAuthorization: vi.fn(),
      addListener: vi.fn(),
      getDeviceStatus: vi.fn(),
      link: vi.fn(),
      unlink: vi.fn(),
      refreshJobs: vi.fn(),
      runNow: vi.fn(),
      stopRun: vi.fn(),
      requestBatteryExemption: vi.fn(),
      requestNotificationPermission: vi.fn(),
      openNotificationSettings: vi.fn(),
      checkForUpdate: vi.fn(),
      downloadUpdate: vi.fn(),
      installUpdate: vi.fn(),
      pickFolder: vi.fn(),
      pickDocument: vi.fn(),
      requestMediaAccess: vi.fn(),
      getAllFilesAccess: vi.fn(),
      openAllFilesAccessSettings: vi.fn(),
    };
    location = { assign: vi.fn(), reload: vi.fn() };
    session = { clear: vi.fn(), moveTo: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: DeviceCloudSecurityStorage, useValue: session },
        { provide: AuthService, useValue: { user: () => (signedIn ? { userName: 'lucia' } : null) } },
        { provide: SHELL, useValue: { ...BROWSER_SHELL, native: true, configured: serverUrls.length > 0, serverUrls } },
        { provide: DEVICE_CLOUD_BACKUP, useValue: bridge },
        { provide: BROWSER_LOCATION, useValue: location },
      ],
    });
    const fixture = TestBed.createComponent(ServerPage);
    await settle(fixture);
    return fixture;
  }

  const page = (fixture: { nativeElement: unknown }) => fixture.nativeElement as HTMLElement;

  it('asks for the main and the alternative URL, with help about the own CA', async () => {
    const fixture = await render();
    expect(text(fixture, 'h1')).toBe('Conectar con tu servidor');
    expect(page(fixture).querySelector('label[for="server-url"]')?.textContent).toContain('Dirección principal');
    expect(page(fixture).querySelector('label[for="server-alt-url"]')?.textContent).toContain('Dirección alternativa');
    expect(page(fixture).textContent).toContain('certificado de tu autoridad');
  });

  it('starts with the configured URLs', async () => {
    const fixture = await render(['https://nas.local', 'https://alt.example']);
    expect(page(fixture).querySelector<HTMLInputElement>('#server-url')!.value).toBe('https://nas.local');
    expect(page(fixture).querySelector<HTMLInputElement>('#server-alt-url')!.value).toBe('https://alt.example');
  });

  it('calls configureServer and loads the application again', async () => {
    const fixture = await render();
    type(fixture, '#server-url', ' https://nas.local:8443 ');
    submit(fixture);
    await settle(fixture);
    expect(bridge.configureServer).toHaveBeenCalledWith({ url: 'https://nas.local:8443' });
    expect(location.assign).toHaveBeenCalledWith('/');
  });

  it('sends the alternative URL when there is one', async () => {
    const fixture = await render();
    type(fixture, '#server-url', 'https://nas.local');
    type(fixture, '#server-alt-url', 'https://alt.example');
    submit(fixture);
    await settle(fixture);
    expect(bridge.configureServer).toHaveBeenCalledWith({ url: 'https://nas.local', altUrl: 'https://alt.example' });
  });

  async function connect(serverUrls: string[], url: string, altUrl = '') {
    const fixture = await render(serverUrls);
    type(fixture, '#server-url', url);
    type(fixture, '#server-alt-url', altUrl);
    submit(fixture);
    await settle(fixture);
  }

  it('drops the Session when the server changes', async () => {
    await connect(['https://nas.local'], 'https://other.example');
    expect(session.clear).toHaveBeenCalled();
  });

  it('keeps the Session when the addresses are the ones it already had', async () => {
    await connect(['https://nas.local', 'https://alt.example'], 'https://NAS.local/', '');
    expect(location.assign).toHaveBeenCalled();
    expect(session.clear).not.toHaveBeenCalled();
  });

  it.each([
    ['only the other one', 'https://alt.example', '', 'https://alt.example'],
    ['a known one next to a new one', 'https://new.example', 'https://nas.local', 'https://nas.local'],
  ])('keeps the Session and notes a known address when what is left is %s', async (_, url, altUrl, noted) => {
    await connect(['https://nas.local', 'https://alt.example'], url, altUrl);
    expect(session.clear).not.toHaveBeenCalled();
    expect(session.moveTo).toHaveBeenCalledWith(noted);
  });

  it.each([
    [true, '/this-device/unlink'],
    [false, '/setup/server/unlink'],
  ])('keeps the Session when the change is refused, and offers to unlink first (signed in: %s)', async (signedIn, href) => {
    const fixture = await render(['https://nas.local'], signedIn);
    bridge.configureServer.mockRejectedValueOnce(Object.assign(new Error('x'), { code: 'server_change_requires_unlink' }));
    type(fixture, '#server-url', 'https://other.example');
    submit(fixture);
    await settle(fixture);
    expect(session.clear).not.toHaveBeenCalled();
    expect(page(fixture).querySelector(`a[href="${href}"]`)?.textContent).toContain('Desvincular este móvil');
    expect(page(fixture).textContent).toContain('Este móvil está vinculado a tu servidor actual');
  });

  it('asks for the main URL before calling the app', async () => {
    const fixture = await render();
    submit(fixture);
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBe('Escribe la dirección principal del servidor');
    expect(bridge.configureServer).not.toHaveBeenCalled();
  });

  it.each([
    ['invalid_server_url', 'La dirección no es válida'],
    ['server_not_reachable', 'No se pudo conectar con el servidor'],
    ['server_change_requires_unlink', 'desvincula antes este dispositivo'],
    ['cancelled_by_user', 'Cancelado: no se ha cambiado nada'],
    ['bridge_unsupported', 'Android System WebView'],
  ])('shows a text for %s and stays', async (code, expected) => {
    const fixture = await render();
    bridge.configureServer.mockRejectedValueOnce(Object.assign(new Error(code), { code }));
    type(fixture, '#server-url', 'https://nas.local');
    submit(fixture);
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toContain(expected);
    expect(location.assign).not.toHaveBeenCalled();
  });
});

describe('start of the app failed (issue 0244)', () => {
  it.each([
    ['bridge_unsupported', 'Actualiza «Android System WebView»'],
    ['unknown', 'No se pudo leer la configuración'],
  ])('%s', async (code, expected) => {
    const location = { reload: vi.fn() };
    TestBed.configureTestingModule({ providers: [{ provide: BROWSER_LOCATION, useValue: location }] });
    const fixture = TestBed.createComponent(ShellError);
    fixture.componentRef.setInput('code', code);
    await settle(fixture);
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('h1')?.textContent).toContain('No se pudo iniciar la app');
    expect(element.textContent).toContain(expected);
    element.querySelector('button')!.click();
    expect(location.reload).toHaveBeenCalled();
  });
});
