import { UpdateStatus } from '../../shared/native/bridge';
import { BROWSER_SHELL, SHELL } from '../../shared/native/shell';
import { ThisDevicePage } from './this-device-page';
import { Fakes, bridgeFailure, button, click, content, device, fakes, host, linkedPhone, phone, render } from './this-device-testing';
import { TestBed } from '@angular/core/testing';
import { settle } from '../form-testing';

const current: UpdateStatus = { installedVersion: '1.0.0', downloaded: false };
const offered: UpdateStatus = { ...current, available: { version: '1.1.0', sizeBytes: 12 * 1024 * 1024 } };
const downloaded: UpdateStatus = { ...offered, downloaded: true };
const INVALID = 'Este paquete no es una actualización válida de la app instalada';
const OTHER_KEY = 'El APK descargado no está firmado con la misma clave que esta app: no se instala';
const INSTALL_PAGE = 'https://nas.local:8443/devices/install';

function setup(status: UpdateStatus = offered): Fakes {
  const fake = fakes(linkedPhone(), [device('d1', 'Pixel de Lucía')]);
  fake.bridge.checkForUpdate.mockResolvedValue(status);
  fake.bridge.downloadUpdate.mockResolvedValue(downloaded);
  fake.bridge.installUpdate.mockResolvedValue(downloaded);
  return fake;
}

async function open(fake: Fakes) {
  TestBed.overrideProvider(SHELL, { useValue: { ...BROWSER_SHELL, native: true, apiBaseUrl: 'https://nas.local:8443', appVersion: '1.0.0' } });
  return render(ThisDevicePage, fake);
}

const alert = (fixture: Parameters<typeof host>[0]) => host(fixture).querySelector('app-app-update [role="alert"]')?.textContent!.trim() ?? '';

describe('«Versión de la app» (issue 0251)', () => {
  it('shows the installed version and says it is up to date', async () => {
    const fake = setup(current);
    const fixture = await open(fake);
    expect(content(fixture)).toContain('Versión instalada: 1.0.0');
    expect(content(fixture)).toContain('La app está al día');
    expect(button(fixture, 'Descargar')).toBeUndefined();
  });

  it('downloads and installs the offered version, without asking for a confirmation of its own', async () => {
    const fake = setup();
    const fixture = await open(fake);
    expect(content(fixture)).toContain('Hay una versión nueva: 1.1.0 (12 MB)');
    expect(button(fixture, 'Instalar')).toBeUndefined();
    await click(fixture, 'Descargar');
    expect(content(fixture)).toContain('La actualización está descargada y comprobada');
    await click(fixture, 'Instalar');
    expect(fake.bridge.installUpdate).toHaveBeenCalledTimes(1);
    expect(alert(fixture)).toBe('');
  });

  it('shows an indeterminate indicator while it downloads and does not start twice', async () => {
    const fake = setup();
    let finish!: (status: UpdateStatus) => void;
    fake.bridge.downloadUpdate.mockReturnValue(new Promise<UpdateStatus>((resolve) => (finish = resolve)));
    const fixture = await open(fake);
    await click(fixture, 'Descargar');
    const progress = host(fixture).querySelector('app-app-update progress');
    expect(progress).not.toBeNull();
    expect(progress!.hasAttribute('value')).toBe(false);
    expect(content(fixture)).toContain('Descargando la actualización');
    expect(content(fixture)).not.toContain('%');
    expect(button(fixture, 'Descargar')!.disabled).toBe(true);
    finish(downloaded);
  });

  it.each([
    ['update_signature_mismatch', OTHER_KEY],
    ['update_hash_mismatch', 'El APK descargado está dañado: vuelve a descargarlo'],
    ['network', 'No se pudo conectar con el servidor'],
  ])('explains a download rejected with %s and lets it be repeated', async (code, text) => {
    const fake = setup();
    fake.bridge.downloadUpdate.mockRejectedValueOnce(bridgeFailure(code));
    const fixture = await open(fake);
    await click(fixture, 'Descargar');
    expect(alert(fixture)).toContain(text);
    expect(content(fixture)).not.toContain('desinstal');
    expect(button(fixture, 'Instalar')).toBeUndefined();
    await click(fixture, 'Descargar');
    expect(alert(fixture)).toBe('');
    expect(button(fixture, 'Instalar')).toBeDefined();
  });

  it.each(['package_name', 'version_code', 'min_sdk', 'unreadable'])('gives the general text to a rejection whose data says %s', async (failure) => {
    const fake = setup();
    fake.bridge.downloadUpdate.mockRejectedValueOnce(bridgeFailure('update_signature_mismatch', { failure }));
    const fixture = await open(fake);
    await click(fixture, 'Descargar');
    expect(alert(fixture)).toBe(INVALID);
  });

  it('offers to download again a file refused when installing', async () => {
    const fake = setup(downloaded);
    fake.bridge.installUpdate.mockRejectedValue(bridgeFailure('update_signature_mismatch'));
    const fixture = await open(fake);
    await click(fixture, 'Instalar');
    expect(alert(fixture)).toBe(OTHER_KEY);
    expect(button(fixture, 'Instalar')).toBeUndefined();
    expect(button(fixture, 'Descargar')).toBeDefined();
  });

  it.each(['cancelled_by_user', 'unknown_sources_not_allowed'])('does not treat %s as an error and keeps the download', async (code) => {
    const fake = setup(downloaded);
    fake.bridge.installUpdate.mockRejectedValue(bridgeFailure(code));
    const fixture = await open(fake);
    await click(fixture, 'Instalar');
    expect(alert(fixture)).toBe('');
    expect(content(fixture)).toContain('No se ha instalado nada');
    expect(button(fixture, 'Instalar')!.disabled).toBe(false);
  });

  it('asks to free space, saying how much the download takes, when the call resolves with disk_full', async () => {
    const fake = setup();
    fake.bridge.downloadUpdate.mockResolvedValue({ ...offered, failure: 'disk_full' });
    const fixture = await open(fake);
    await click(fixture, 'Descargar');
    expect(alert(fixture)).toBe('No hay espacio suficiente para la actualización: libera espacio en el móvil y vuelve a intentarlo. La descarga ocupa 12 MB.');
  });

  it.each([
    ['integrity', 'El APK descargado está dañado: vuelve a descargarlo'],
    ['signature', OTHER_KEY],
    ['package_name', INVALID],
    ['version_code', INVALID],
    ['min_sdk', INVALID],
    ['unreadable', INVALID],
    ['network', 'No se pudo conectar con el servidor. Comprueba la conexión y vuelve a intentarlo'],
  ] as const)('reads the failure %s of a resolved status', async (failure, text) => {
    const fixture = await open(setup({ ...offered, failure }));
    expect(alert(fixture)).toBe(text);
  });

  it('keeps the page usable when the catalogue cannot be read, and checks again on request', async () => {
    const fake = setup(current);
    fake.bridge.checkForUpdate.mockRejectedValueOnce(bridgeFailure('network'));
    const fixture = await open(fake);
    expect(alert(fixture)).toContain('No se pudo conectar con el servidor');
    expect(content(fixture)).not.toContain('La app está al día');
    await click(fixture, 'Buscar actualizaciones');
    expect(alert(fixture)).toBe('');
    expect(content(fixture)).toContain('La app está al día');
  });

  it.each(['UNIMPLEMENTED', 'bridge_unsupported'])('sends to the install page in the browser when the APK answers %s', async (code) => {
    const fake = setup();
    fake.bridge.checkForUpdate.mockRejectedValue(bridgeFailure(code));
    const fixture = await open(fake);
    expect(content(fixture)).toContain(`abre esta página en el navegador: ${INSTALL_PAGE}`);
    expect(content(fixture)).toContain('Android System WebView');
    expect(button(fixture, 'Buscar actualizaciones')).toBeUndefined();
    expect(alert(fixture)).toBe('');
  });

  it('is offered when the server no longer accepts the protocol of the app', async () => {
    const fake = setup();
    fake.bridge.getDeviceStatus.mockResolvedValue(linkedPhone({ credentialState: 'protocol_unsupported' }));
    const fixture = await open(fake);
    expect(button(fixture, 'Descargar')).toBeDefined();
  });

  it('is not asked on a phone that is not linked: there is no catalogue for it', async () => {
    const fake = fakes(phone());
    const fixture = await open(fake);
    expect(content(fixture)).not.toContain('Versión de la app');
    expect(fake.bridge.checkForUpdate).not.toHaveBeenCalled();
  });

  it('checks once the connection is back when it was opened without it', async () => {
    const fake = setup();
    fake.online.set(false);
    const fixture = await open(fake);
    expect(fake.bridge.checkForUpdate).not.toHaveBeenCalled();
    fake.online.set(true);
    await settle(fixture);
    expect(content(fixture)).toContain('Hay una versión nueva: 1.1.0 (12 MB)');
  });

  const announcement = { key: 'updateAvailable', severity: 'info', at: '2026-12-01T08:00:00Z' } as const;

  it('checks again when the phone announces a new version, instead of saying it is up to date', async () => {
    const fake = setup(current);
    const fixture = await open(fake);
    fake.bridge.getDeviceStatus.mockResolvedValue(linkedPhone({ notices: [announcement] }));
    fake.bridge.checkForUpdate.mockResolvedValue(offered);
    fake.statusChanged();
    await settle(fixture);
    expect(content(fixture)).toContain('Hay una versión nueva: 1.1.0 (12 MB)');
    expect(content(fixture)).not.toContain('La app está al día');
  });

  it('does not say it is up to date beside the announcement, even if the check finds nothing', async () => {
    const fake = setup(current);
    fake.bridge.getDeviceStatus.mockResolvedValue(linkedPhone({ notices: [announcement] }));
    const fixture = await open(fake);
    expect(content(fixture)).toContain('Hay una versión nueva de la app');
    expect(content(fixture)).not.toContain('La app está al día');
  });

  it('checks again when the app comes back to the front, keeping what it said of the installation', async () => {
    const fake = setup(downloaded);
    fake.bridge.checkForUpdate.mockResolvedValue(downloaded);
    fake.bridge.installUpdate.mockRejectedValue(bridgeFailure('cancelled_by_user'));
    const fixture = await open(fake);
    await click(fixture, 'Instalar');
    fake.bridge.checkForUpdate.mockClear();
    vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
    document.dispatchEvent(new Event('visibilitychange'));
    await settle(fixture);
    expect(fake.bridge.checkForUpdate).toHaveBeenCalledTimes(1);
    expect(content(fixture)).toContain('No se ha instalado nada');
    vi.restoreAllMocks();
  });

  it('moves the focus to the result of the download, as «Descargar» gives way to «Instalar»', async () => {
    const fixture = await open(setup());
    await click(fixture, 'Descargar');
    expect(document.activeElement?.textContent?.trim()).toBe('La actualización está descargada y comprobada.');
  });

  it('keeps the focus in the section when the download fails', async () => {
    const fake = setup();
    fake.bridge.downloadUpdate.mockRejectedValue(bridgeFailure('network'));
    const fixture = await open(fake);
    await click(fixture, 'Descargar');
    expect(document.activeElement?.textContent?.trim()).toBe('Versión de la app');
  });
});
