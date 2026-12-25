import { HttpErrorResponse } from '@angular/common/http';
import { throwError } from 'rxjs';
import { bridgeFailure, content, device, fakes, host, link, linkedPhone, phone, render } from './this-device-testing';
import { ThisDevicePage } from './this-device-page';

const href = (fixture: Parameters<typeof host>[0], name: string) => link(fixture, name)?.getAttribute('href');

describe('«Este móvil» (issue 0247)', () => {
  it('offers to link a phone without credential', async () => {
    const fixture = await render(ThisDevicePage, fakes(phone()));
    expect(content(fixture)).toContain('Este móvil no está vinculado');
    expect(href(fixture, 'Hacer copia de este móvil')).toBe('/this-device/link');
  });

  it('shows the linked Device with its copies and the way out', async () => {
    const fixture = await render(ThisDevicePage, fakes(linkedPhone(), [device('d1', 'Pixel de Lucía')]));
    expect(content(fixture)).toContain('Pixel de Lucía');
    expect(href(fixture, 'Ver las copias')).toBe('/devices/d1/jobs');
    expect(href(fixture, 'Desvincular este móvil')).toBe('/this-device/unlink');
  });

  it('offers to relink, and to unlink', async () => {
    const fixture = await render(ThisDevicePage, fakes(linkedPhone({ credentialState: 'relink_required' }), [device('d1', 'x', { status: 'relink_required' })]));
    expect(href(fixture, 'Revincular')).toBe('/this-device/link');
    expect(href(fixture, 'Desvincular este móvil')).toBe('/this-device/unlink');
  });

  it('says a phone revoked in the web was revoked', async () => {
    const fake = fakes(linkedPhone(), [device('d1', 'x', { status: 'revoked' })]);
    const fixture = await render(ThisDevicePage, fake);
    expect(fake.api.list).toHaveBeenCalledWith({ includeRevoked: true });
    expect(content(fixture)).toContain('Este móvil se revocó');
    expect(href(fixture, 'Vincular como Dispositivo nuevo')).toBe('/this-device/link');
  });

  it.each([
    ['the owner name is not the one of the Session', linkedPhone({ deviceId: 'theirs', ownerUserName: 'pablo' })],
    ['the Device is not one of the Session', linkedPhone({ deviceId: 'theirs', ownerUserName: undefined })],
  ])('offers no action when %s', async (_label, status) => {
    const fixture = await render(ThisDevicePage, fakes(status));
    expect(content(fixture)).toContain('Este móvil hace copias para otra cuenta');
    expect(host(fixture).querySelectorAll('a, button')).toHaveLength(1);
    expect(link(fixture, 'Desvincular solo en este móvil')?.getAttribute('href')).toBe('/setup/server/unlink');
  });

  it('offers no action while it cannot tell whose phone it is', async () => {
    const fake = fakes(linkedPhone({ ownerUserName: undefined }));
    fake.api.list.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    const fixture = await render(ThisDevicePage, fake);
    expect(content(fixture)).toContain('No se ha podido comprobar de qué cuenta es este móvil');
    expect(link(fixture, 'Desvincular este móvil')).toBeUndefined();
  });

  it.each([
    ['link_pending_confirmation', 'Falta confirmar la vinculación'],
    ['link_outcome_unknown', 'No se sabe si el móvil quedó vinculado'],
  ])('leads to finish the link in %s', async (state, expected) => {
    const fixture = await render(ThisDevicePage, fakes(phone({ credentialState: state as 'link_outcome_unknown' })));
    expect(content(fixture)).toContain(expected);
    expect(href(fixture, 'Terminar la vinculación')).toBe('/this-device/link');
  });

  it('asks to free space when the credential could not be saved', async () => {
    const fixture = await render(ThisDevicePage, fakes(linkedPhone({ credentialState: 'credential_not_persisted' }), [device('d1', 'x')]));
    expect(content(fixture)).toContain('libera espacio');
  });

  it('says the credential cannot be read now', async () => {
    const fixture = await render(ThisDevicePage, fakes(phone({ credentialState: undefined })));
    expect(content(fixture)).toContain('No se puede leer el estado de la vinculación');
  });

  it('shows the failure of the bridge', async () => {
    const fake = fakes();
    fake.bridge.getDeviceStatus.mockRejectedValue(bridgeFailure('bridge_unsupported'));
    const fixture = await render(ThisDevicePage, fake);
    expect(content(fixture)).toContain('Android System WebView');
  });
});
