import { DeviceStatus } from '../../shared/native/bridge';
import { ThisDevicePage } from './this-device-page';
import { bridgeFailure, button, click, content, device, fakes, linkedPhone, render } from './this-device-testing';

const ACTIVE = 'Optimización de batería activa: las copias pueden retrasarse';
const EXEMPT = 'Sin restricciones de batería';
const ASK = 'Quitar las restricciones de batería';

function setup(over: Partial<DeviceStatus> = {}) {
  let status = linkedPhone({ battery: { optimizationExempt: false, powerSaveOrIdle: false }, ...over });
  const fake = fakes(status, [device('d1', 'Pixel de Lucía')]);
  fake.bridge.getDeviceStatus.mockImplementation(async () => status);
  return { fake, change: (next: Partial<DeviceStatus>) => (status = { ...status, ...next }) };
}

describe('«Este móvil»: batería y notificaciones (issue 0249)', () => {
  it('explains the card and asks for nothing by itself', async () => {
    const { fake } = setup();
    const fixture = await render(ThisDevicePage, fake);
    expect(content(fixture)).toContain(ACTIVE);
    expect(content(fixture)).toContain('Mejorar la puntualidad de las copias');
    expect(content(fixture)).toContain('consume algo más de batería');
    expect(fake.bridge.requestBatteryExemption).not.toHaveBeenCalled();
    expect(fake.bridge.requestNotificationPermission).not.toHaveBeenCalled();
    expect(fake.bridge.openNotificationSettings).not.toHaveBeenCalled();
  });

  it('shows «Sin restricciones de batería» once the person accepts', async () => {
    const { fake, change } = setup();
    fake.bridge.requestBatteryExemption.mockImplementation(async () => {
      change({ battery: { optimizationExempt: true, powerSaveOrIdle: false } });
    });
    const fixture = await render(ThisDevicePage, fake);
    await click(fixture, ASK);
    expect(content(fixture)).toContain(EXEMPT);
    expect(content(fixture)).not.toContain(ACTIVE);
    expect(button(fixture, ASK)).toBeUndefined();
  });

  it('keeps saying it is active when the person rejects, and does not ask again', async () => {
    const { fake } = setup();
    const fixture = await render(ThisDevicePage, fake);
    await click(fixture, ASK);
    fake.statusChanged();
    await fixture.whenStable();
    expect(content(fixture)).toContain(ACTIVE);
    expect(fake.bridge.requestBatteryExemption).toHaveBeenCalledTimes(1);
  });

  it('says when the phone is saving power', async () => {
    const { fake } = setup({ battery: { optimizationExempt: true, powerSaveOrIdle: true } });
    const fixture = await render(ThisDevicePage, fake);
    expect(content(fixture)).toContain('El móvil está ahora en ahorro de energía o en reposo.');
  });

  it('asks for the notification permission only from its button, and opens the settings', async () => {
    const { fake, change } = setup({ notificationsAllowed: false });
    fake.bridge.requestNotificationPermission.mockImplementation(async () => {
      change({ notificationsAllowed: true });
    });
    const fixture = await render(ThisDevicePage, fake);
    expect(content(fixture)).toContain('Las notificaciones no están permitidas: las copias se hacen igual, pero no avisan.');
    await click(fixture, 'Permitir notificaciones');
    expect(content(fixture)).toContain('Notificaciones permitidas');
    expect(button(fixture, 'Permitir notificaciones')).toBeUndefined();
    await click(fixture, 'Abrir los ajustes de notificaciones');
    expect(fake.bridge.openNotificationSettings).toHaveBeenCalledTimes(1);
  });

  it('says so when the installed app cannot do it', async () => {
    const { fake } = setup();
    fake.bridge.requestBatteryExemption.mockRejectedValue(bridgeFailure('UNIMPLEMENTED'));
    const fixture = await render(ThisDevicePage, fake);
    await click(fixture, ASK);
    expect(content(fixture)).toContain('Esta versión de la app no puede hacerlo: actualiza la app.');
  });
});
