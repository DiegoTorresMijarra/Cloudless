import { bridgeFailure, button, choose, click, content, device, fakes, host, link, linkedPhone, phone, render } from './this-device-testing';
import { UnlinkDevicePage } from './unlink-device-page';

const mine = () => fakes(linkedPhone(), [device('d1', 'Pixel de Lucía')]);
const radios = (fixture: Parameters<typeof host>[0]) => [...host(fixture).querySelectorAll<HTMLInputElement>('input[type="radio"]')];

describe('«Desvincular este móvil» (issue 0247)', () => {
  it('offers the three modes with «Revincular más tarde» by default', async () => {
    const fixture = await render(UnlinkDevicePage, mine());
    expect(radios(fixture).map((r) => [r.value, r.checked])).toEqual([
      ['relink', true],
      ['revoke', false],
      ['local', false],
    ]);
    for (const label of ['Revincular más tarde', 'Revocar', 'Solo en este móvil']) expect(content(fixture)).toContain(label);
  });

  it.each(['relink', 'revoke', 'local'])('unlinks with mode %s without a dialog of the web', async (mode) => {
    const fake = mine();
    const fixture = await render(UnlinkDevicePage, fake);
    await choose(fixture, mode);
    await click(fixture, 'Desvincular');
    expect(fake.bridge.unlink).toHaveBeenCalledWith({ mode });
    expect(content(fixture)).toContain('Este móvil ya no está vinculado');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(content(fixture).includes('El servidor no se entera: si sigue en «Dispositivos», revócalo allí')).toBe(mode === 'local');
  });

  it('offers «Solo en este móvil» when the server cannot be reached', async () => {
    const fake = mine();
    fake.bridge.unlink.mockRejectedValueOnce(bridgeFailure('network'));
    const fixture = await render(UnlinkDevicePage, fake);
    await click(fixture, 'Desvincular');
    expect(content(fixture)).toContain('No se pudo conectar con el servidor');
    expect(content(fixture)).toContain('El servidor no se entera: si sigue en «Dispositivos», revócalo allí');
    await click(fixture, 'Desvincular solo en este móvil');
    expect(fake.bridge.unlink).toHaveBeenLastCalledWith({ mode: 'local' });
  });

  it('offers the web or this phone only when the credential is dead', async () => {
    const fake = mine();
    fake.bridge.unlink.mockRejectedValueOnce(bridgeFailure(null, { credentialState: 'relink_required' }));
    const fixture = await render(UnlinkDevicePage, fake);
    await choose(fixture, 'revoke');
    await click(fixture, 'Desvincular');
    expect(content(fixture)).toContain('revócalo desde la web');
    expect(link(fixture, 'Revocarlo en «Dispositivos»')?.getAttribute('href')).toBe('/devices');
    await click(fixture, 'Desvincular solo en este móvil');
    expect(fake.bridge.unlink).toHaveBeenLastCalledWith({ mode: 'local' });
  });

  it('says nothing changed when the native confirmation is cancelled', async () => {
    const fake = mine();
    fake.bridge.unlink.mockRejectedValueOnce(bridgeFailure('cancelled_by_user'));
    const fixture = await render(UnlinkDevicePage, fake);
    await click(fixture, 'Desvincular');
    expect(content(fixture)).toContain('Cancelado: no se ha cambiado nada');
    expect(button(fixture, 'Desvincular')).toBeDefined();
  });

  it('works without connection, from what the phone says about its owner', async () => {
    const fake = mine();
    fake.online.set(false);
    fake.api.list.mockImplementation(() => {
      throw new Error('offline');
    });
    const fixture = await render(UnlinkDevicePage, fake);
    expect(button(fixture, 'Desvincular')!.disabled).toBe(false);
  });

  it('offers nothing for the phone of another account', async () => {
    const fixture = await render(UnlinkDevicePage, fakes(linkedPhone({ deviceId: 'theirs', ownerUserName: 'pablo' })));
    expect(content(fixture)).toContain('Este móvil hace copias para otra cuenta');
    expect(host(fixture).querySelectorAll('button, input')).toHaveLength(0);
    expect(link(fixture, 'Desvincular solo en este móvil')?.getAttribute('href')).toBe('/setup/server/unlink');
  });

  it('says the phone is not linked', async () => {
    const fixture = await render(UnlinkDevicePage, fakes(phone()));
    expect(content(fixture)).toContain('Este móvil no está vinculado');
    expect(button(fixture, 'Desvincular')).toBeUndefined();
  });

  it('moves the focus to the title once unlinked, as the options go away', async () => {
    const fixture = await render(UnlinkDevicePage, mine());
    await click(fixture, 'Desvincular');
    expect(document.activeElement).toBe(host(fixture).querySelector('h1'));
  });
});
