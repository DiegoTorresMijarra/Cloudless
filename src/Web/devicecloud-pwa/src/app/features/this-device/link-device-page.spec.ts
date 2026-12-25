import { HttpErrorResponse } from '@angular/common/http';
import { Subject, throwError } from 'rxjs';
import { settle, type } from '../form-testing';
import { LinkDevicePage } from './link-device-page';
import { LUCIA, bridgeFailure, button, choose, click, content, device, fakes, host, issued, link, linkedPhone, phone, render } from './this-device-testing';

const REJECTED = 'Se canceló: el móvil no hace copias para esa cuenta';
const THEFT = 'Si sospechas un robo, revoca el Dispositivo en lugar de revincularlo';
const name = (fixture: Parameters<typeof host>[0]) => host(fixture).querySelector<HTMLInputElement>('#device-name')!;

describe('«Vincular este móvil» (issue 0247)', () => {
  beforeEach(() => {
    vi.spyOn(navigator, 'userAgent', 'get').mockReturnValue('Mozilla/5.0 (Linux; Android 14; Pixel 7 Build/UQ1A; wv) AppleWebKit/537.36');
  });
  afterEach(() => vi.restoreAllMocks());

  it('proposes the model as an editable name and links with a code asked just before', async () => {
    const fake = fakes();
    const fixture = await render(LinkDevicePage, fake);
    expect(content(fixture)).toContain('Vincular este móvil');
    expect(name(fixture).value).toBe('Pixel 7');
    expect(fake.api.issueLinkCode).not.toHaveBeenCalled();
    type(fixture, '#device-name', '  Pixel de Lucía ');
    fake.bridge.getDeviceStatus.mockResolvedValue(linkedPhone());
    await click(fixture, 'Vincular este móvil');
    expect(fake.api.issueLinkCode.mock.calls).toEqual([[]]);
    expect(fake.bridge.link).toHaveBeenCalledWith({ code: 'CODE-1', deviceName: 'Pixel de Lucía' });
    expect(content(fixture)).toContain('El móvil está vinculado');
    expect(link(fixture, 'Crear la primera copia')?.getAttribute('href')).toBe('/devices/d1/jobs');
  });

  it.each(['', '   ', 'a\u0007b', '«»""', 'x'.repeat(61)])('refuses the name %j without asking for a code', async (value) => {
    const fake = fakes();
    const fixture = await render(LinkDevicePage, fake);
    type(fixture, '#device-name', value);
    await click(fixture, 'Vincular este móvil');
    expect(content(fixture)).toContain('El nombre del Dispositivo debe tener entre 1 y 60 caracteres');
    expect(fake.api.issueLinkCode).not.toHaveBeenCalled();
  });

  it('says the limit and the quotes rule beside the name, and sends it as the phone will keep it', async () => {
    const fake = fakes();
    const fixture = await render(LinkDevicePage, fake);
    const hint = name(fixture).getAttribute('aria-describedby');
    expect(hint && host(fixture).querySelector(`#${hint}`)?.textContent).toContain('Hasta 60 caracteres. Las comillas se quitan.');
    type(fixture, '#device-name', 'Pixel  de “Lucía”');
    await click(fixture, 'Vincular este móvil');
    expect(fake.bridge.link).toHaveBeenCalledWith({ code: 'CODE-1', deviceName: 'Pixel de Lucía' });
  });

  it('counts characters and not UTF-16 units', async () => {
    const fake = fakes();
    const fixture = await render(LinkDevicePage, fake);
    type(fixture, '#device-name', '😀'.repeat(60));
    await click(fixture, 'Vincular este móvil');
    expect(fake.bridge.link).toHaveBeenCalled();
  });

  it('asks for a new code and retries once, without the user, after invalid_grant', async () => {
    const fake = fakes();
    fake.bridge.link.mockRejectedValueOnce(bridgeFailure('invalid_grant'));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    expect(fake.bridge.link.mock.calls.map(([options]) => options.code)).toEqual(['CODE-1', 'CODE-2']);
    expect(content(fixture)).toContain('El móvil está vinculado');
  });

  it('does not loop on invalid_grant', async () => {
    const fake = fakes();
    fake.bridge.link.mockRejectedValue(bridgeFailure('invalid_grant'));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    expect(fake.bridge.link).toHaveBeenCalledTimes(2);
    expect(content(fixture)).toContain('El código de vinculación ha caducado o ya se usó');
  });

  it('says it was cancelled when the owner account is rejected', async () => {
    const fake = fakes();
    fake.bridge.link.mockRejectedValue(bridgeFailure('link_rejected', { revoked: true }));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    expect(content(fixture)).toContain(REJECTED);
    expect(link(fixture, 'Revocarlo en «Dispositivos»')).toBeUndefined();
  });

  const STILL_PENDING = 'Cancelado: el móvil sigue pendiente de volver a vincularse';

  it.each([true, false])('keeps a rejected relink pending and offers it again (revoked: %s, Q148.3)', async (revoked) => {
    const fake = fakes(linkedPhone({ credentialState: 'relink_required' }), [device('d1', 'Pixel de Lucía', { status: 'relink_required' })]);
    fake.bridge.link.mockRejectedValue(bridgeFailure('link_rejected', { revoked }));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Revincular');
    expect(content(fixture)).toContain(STILL_PENDING);
    expect(content(fixture)).not.toContain(REJECTED);
    expect(link(fixture, 'Revocarlo en «Dispositivos»')).toBeUndefined();
    expect(button(fixture, 'Revincular')!.disabled).toBe(false);
  });

  it('keeps a rejected take-over pending too (Q148.3)', async () => {
    const fake = fakes(phone({ credentialState: 'link_outcome_unknown' }), [device('d1', 'Pixel 7')]);
    fake.bridge.link.mockRejectedValue(bridgeFailure('link_rejected', { revoked: false }));
    const fixture = await render(LinkDevicePage, fake);
    await choose(fixture, 'd1');
    await click(fixture, 'Terminar la vinculación');
    expect(content(fixture)).toContain(STILL_PENDING);
    expect(link(fixture, 'Revocarlo en «Dispositivos»')).toBeUndefined();
    expect(button(fixture, 'Terminar la vinculación')).toBeDefined();
  });

  it('says the Device stayed on the server when the rejection did not reach it', async () => {
    const fake = fakes();
    fake.bridge.link.mockRejectedValue(bridgeFailure('link_rejected', { revoked: false }));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    expect(content(fixture)).toContain(REJECTED);
    expect(content(fixture)).toContain('El Dispositivo quedó en el servidor');
    expect(link(fixture, 'Revocarlo en «Dispositivos»')?.getAttribute('href')).toBe('/devices');
  });

  it('believes the plugin over its own deduction when it says whether the Device existed', async () => {
    const fake = fakes(linkedPhone({ credentialState: 'relink_required' }), [device('d1', 'Pixel de Lucía', { status: 'relink_required' })]);
    fake.bridge.link.mockRejectedValue(bridgeFailure('link_rejected', { revoked: false, existingDevice: false }));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Revincular');
    expect(content(fixture)).toContain(REJECTED);
    expect(content(fixture)).not.toContain(STILL_PENDING);
    expect(link(fixture, 'Revocarlo en «Dispositivos»')).toBeDefined();
  });

  it.each([
    ['says it did', { revoked: false, existingDevice: true }, true],
    ['says it did not', { revoked: true, existingDevice: false }, false],
    ['says nothing', { revoked: true }, false],
  ])('words a rejection while finishing a link when the plugin %s', async (_label, data, pending) => {
    const fake = fakes(linkedPhone({ credentialState: 'link_pending_confirmation' }), [device('d1', 'Pixel de Lucía')]);
    fake.bridge.link.mockRejectedValue(bridgeFailure('link_rejected', data));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Terminar la vinculación');
    expect(content(fixture)).toContain(pending ? STILL_PENDING : REJECTED);
    expect(button(fixture, 'Terminar la vinculación')).toBeDefined();
    expect(link(fixture, 'Revocarlo en «Dispositivos»')).toBeUndefined();
  });

  it.each([
    ['cancelled_by_user', 'Cancelado: no se ha cambiado nada'],
    ['network', 'No se pudo conectar con el servidor'],
    ['credential_not_persisted', 'libera espacio'],
  ])('shows a text for %s', async (code, expected) => {
    const fake = fakes();
    fake.bridge.link.mockRejectedValue(bridgeFailure(code));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    expect(content(fixture)).toContain(expected);
  });

  it('finishes a link waiting for confirmation without a new code', async () => {
    const fake = fakes(linkedPhone({ credentialState: 'link_pending_confirmation' }), [device('d1', 'Pixel de Lucía')]);
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Terminar la vinculación');
    expect(fake.api.issueLinkCode).not.toHaveBeenCalled();
    expect(fake.bridge.link).toHaveBeenCalledWith({ code: '', deviceName: 'Pixel de Lucía' });
  });

  it('keeps the code out of the URL, the storage and the page', async () => {
    const fake = fakes();
    const before = location.href;
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    expect(fake.bridge.link).toHaveBeenCalled();
    expect(location.href).toBe(before);
    expect(JSON.stringify({ ...localStorage, ...sessionStorage })).not.toContain('CODE-1');
    expect(host(fixture).innerHTML).not.toContain('CODE-1');
  });

  describe('after a lost response', () => {
    const lost = () =>
      fakes(phone({ credentialState: 'link_outcome_unknown' }), [
        device('old', 'Tablet'),
        device('new', 'Pixel 7', { linkedAt: new Date(Date.now() - 60_000).toISOString() }),
        device('pc', 'Portátil', { platform: 'windows' }),
        device('gone', 'Pixel 7', { status: 'revoked' }),
        device('wait', 'Otro', { status: 'relink_required' }),
      ]);
    const radios = (fixture: Parameters<typeof host>[0]) => [...host(fixture).querySelectorAll<HTMLInputElement>('input[type="radio"]')];

    it('lists the active and relink-pending Android Devices, marks the probable one and chooses none', async () => {
      const fixture = await render(LinkDevicePage, lost());
      expect(radios(fixture).map((r) => r.value)).toEqual(['old', 'new', 'wait']);
      expect(radios(fixture).map((r) => r.closest('label')!.textContent!.includes('Probable'))).toEqual([false, true, false]);
      expect(radios(fixture).some((r) => r.checked)).toBe(false);
      expect(button(fixture, 'Terminar la vinculación')!.disabled).toBe(true);
    });

    it('marks as probable a Device whose name only differs in what the phone drops', async () => {
      const fake = fakes(phone({ credentialState: 'link_outcome_unknown', deviceName: 'Pixel  de «Lucía»' }), [
        device('new', 'Pixel de "Lucía"', { linkedAt: new Date().toISOString() }),
      ]);
      const fixture = await render(LinkDevicePage, fake);
      expect(radios(fixture)[0].closest('label')!.textContent).toContain('Probable');
    });

    it('forces the relink of the chosen Device and links with its code', async () => {
      const fake = lost();
      const fixture = await render(LinkDevicePage, fake);
      await choose(fixture, 'new');
      await click(fixture, 'Terminar la vinculación');
      expect(fake.api.forceRelink).toHaveBeenCalledWith('new');
      expect(fake.api.issueLinkCode).toHaveBeenCalledWith('new');
      expect(fake.bridge.link).toHaveBeenCalledWith({ code: 'CODE-1', deviceName: 'Pixel 7', relinkDeviceId: 'new' });
      expect(fake.api.forceRelink.mock.invocationCallOrder[0]).toBeLessThan(fake.api.issueLinkCode.mock.invocationCallOrder[0]);
      expect(content(fixture)).toContain('El móvil está vinculado');
    });

    it('does not force the relink twice when it has to be repeated', async () => {
      const fake = lost();
      fake.bridge.link.mockRejectedValueOnce(bridgeFailure('network'));
      const fixture = await render(LinkDevicePage, fake);
      await choose(fixture, 'new');
      await click(fixture, 'Terminar la vinculación');
      await click(fixture, 'Terminar la vinculación');
      expect(fake.api.forceRelink).toHaveBeenCalledTimes(1);
      expect(fake.bridge.link).toHaveBeenCalledTimes(2);
    });

    it('says the Device now needs relinking when the confirmation is rejected after forcing it', async () => {
      const fake = lost();
      fake.bridge.link.mockRejectedValueOnce(bridgeFailure('cancelled_by_user'));
      const fixture = await render(LinkDevicePage, fake);
      await choose(fixture, 'new');
      await click(fixture, 'Terminar la vinculación');
      expect(content(fixture)).not.toContain('no se ha cambiado nada');
      expect(content(fixture)).toContain('el Dispositivo ya necesita revincularse');
    });

    it('goes on when the Device was already pending of relink', async () => {
      const fake = lost();
      fake.api.forceRelink.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'device_not_active' } })));
      const fixture = await render(LinkDevicePage, fake);
      await choose(fixture, 'new');
      await click(fixture, 'Terminar la vinculación');
      expect(fake.bridge.link).toHaveBeenCalled();
    });

    it('asks only for the relink code of a Device already pending of relink', async () => {
      const fake = lost();
      const fixture = await render(LinkDevicePage, fake);
      await choose(fixture, 'wait');
      await click(fixture, 'Terminar la vinculación');
      expect(fake.api.forceRelink).not.toHaveBeenCalled();
      expect(fake.api.issueLinkCode).toHaveBeenCalledWith('wait');
      expect(fake.bridge.link).toHaveBeenCalledWith({ code: 'CODE-1', deviceName: 'Otro', relinkDeviceId: 'wait' });
      expect(content(fixture)).toContain('El móvil está vinculado');
    });

    it('says nothing changed when it is rejected for a Device that was already pending of relink', async () => {
      const fake = lost();
      fake.bridge.link.mockRejectedValueOnce(bridgeFailure('cancelled_by_user'));
      const fixture = await render(LinkDevicePage, fake);
      await choose(fixture, 'wait');
      await click(fixture, 'Terminar la vinculación');
      expect(content(fixture)).toContain('Cancelado: no se ha cambiado nada');
    });

    it('can link as a new Device when it is none of them', async () => {
      const fake = lost();
      const fixture = await render(LinkDevicePage, fake);
      await click(fixture, 'No es ninguno de ellos');
      await click(fixture, 'Vincular este móvil');
      expect(fake.api.forceRelink).not.toHaveBeenCalled();
      expect(fake.api.issueLinkCode.mock.calls).toEqual([[]]);
    });

    it('shows the list after a link ends with link_outcome_unknown', async () => {
      const fake = fakes(phone(), [device('new', 'Pixel 7', { linkedAt: new Date().toISOString() })]);
      fake.bridge.link.mockImplementation(async () => {
        fake.bridge.getDeviceStatus.mockResolvedValue(phone({ credentialState: 'link_outcome_unknown' }));
        throw bridgeFailure('link_outcome_unknown');
      });
      const fixture = await render(LinkDevicePage, fake);
      await click(fixture, 'Vincular este móvil');
      expect(radios(fixture).map((r) => r.value)).toEqual(['new']);
    });
  });

  it('relinks the same Device and warns about theft', async () => {
    const fake = fakes(linkedPhone({ credentialState: 'relink_required' }), [device('d1', 'Pixel de Lucía', { status: 'relink_required' })]);
    const fixture = await render(LinkDevicePage, fake);
    expect(content(fixture)).toContain(THEFT);
    await click(fixture, 'Revincular');
    expect(fake.api.forceRelink).not.toHaveBeenCalled();
    expect(fake.api.issueLinkCode).toHaveBeenCalledWith('d1');
    expect(fake.bridge.link).toHaveBeenCalledWith({ code: 'CODE-1', deviceName: 'Pixel de Lucía', relinkDeviceId: 'd1' });
    expect(content(fixture)).toContain('El móvil está revinculado');
  });

  it('links a revoked phone as a new Device', async () => {
    const fake = fakes(linkedPhone({ credentialState: 'relink_required' }), [device('d1', 'Pixel de Lucía', { status: 'revoked' })]);
    const fixture = await render(LinkDevicePage, fake);
    expect(content(fixture)).toContain('Este móvil se revocó');
    expect(button(fixture, 'Revincular')).toBeUndefined();
    await click(fixture, 'Vincular como Dispositivo nuevo');
    expect(fake.api.issueLinkCode.mock.calls).toEqual([[]]);
  });

  it('offers nothing for the phone of another account', async () => {
    const fake = fakes(linkedPhone({ deviceId: 'theirs', ownerUserName: 'pablo' }));
    const fixture = await render(LinkDevicePage, fake);
    expect(content(fixture)).toContain('Este móvil hace copias para otra cuenta');
    expect(host(fixture).querySelectorAll('button')).toHaveLength(0);
  });

  it('does not use the code of a Session that ended meanwhile', async () => {
    const fake = fakes();
    const answer = new Subject<ReturnType<typeof issued>>();
    fake.api.issueLinkCode.mockReturnValue(answer);
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    fake.personGone();
    answer.next(issued('CODE-1'));
    answer.complete();
    await settle(fixture);
    expect(fake.api.issueLinkCode).toHaveBeenCalled();
    expect(fake.bridge.link).not.toHaveBeenCalled();
  });

  it('does not show in a new Session the result of the operation of the previous one', async () => {
    const fake = fakes();
    let reject!: (error: unknown) => void;
    fake.bridge.link.mockReturnValue(new Promise((_, fail) => (reject = fail)));
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    fake.personGone();
    fake.user.set({ ...LUCIA, id: 'u-pablo', userName: 'pablo' });
    reject(bridgeFailure('link_rejected', { revoked: true }));
    await settle(fixture);
    expect(content(fixture)).not.toContain(REJECTED);
  });

  it('reads the status again on statusChanged and when the app comes back to the front', async () => {
    const fake = fakes();
    const fixture = await render(LinkDevicePage, fake);
    fake.bridge.getDeviceStatus.mockResolvedValue(linkedPhone({ ownerUserName: 'pablo', deviceId: 'theirs' }));
    fake.statusChanged();
    await settle(fixture);
    expect(content(fixture)).toContain('Este móvil hace copias para otra cuenta');
    fake.bridge.getDeviceStatus.mockResolvedValue(phone());
    document.dispatchEvent(new Event('visibilitychange'));
    await settle(fixture);
    expect(button(fixture, 'Vincular este móvil')).toBeDefined();
  });

  it('cannot ask for a code without connection', async () => {
    const fake = fakes();
    fake.online.set(false);
    const fixture = await render(LinkDevicePage, fake);
    expect(button(fixture, 'Vincular este móvil')!.disabled).toBe(true);
  });

  it('moves the focus to the title once linked, as the form goes away', async () => {
    const fake = fakes();
    const fixture = await render(LinkDevicePage, fake);
    await click(fixture, 'Vincular este móvil');
    expect(document.activeElement).toBe(host(fixture).querySelector('h1'));
  });
});
