import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { settle } from '../form-testing';
import { bridgeFailure, button, click, content, host, link, linkedPhone, phone } from './this-device-testing';
import { UnlinkLocalPage } from './unlink-local-page';

describe('«Desvincular este móvil» without a Session (Q148.2)', () => {
  async function render(status = linkedPhone(), read: () => Promise<unknown> = async () => status) {
    const bridge = { getDeviceStatus: vi.fn(read), unlink: vi.fn(async () => undefined) };
    // No HttpClient, AuthService or API: the screen cannot ask anything of a server.
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: DEVICE_CLOUD_BACKUP, useValue: bridge }] });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(UnlinkLocalPage);
    await settle(fixture);
    return { fixture, bridge, navigate };
  }

  it('offers only «Solo en este móvil» and explains the other two', async () => {
    const { fixture } = await render();
    expect(button(fixture, 'Desvincular solo en este móvil')).toBeDefined();
    expect(host(fixture).querySelectorAll('button, input')).toHaveLength(1);
    expect(content(fixture)).toContain('«Revincular más tarde» y «Revocar» necesitan que inicies sesión');
    expect(content(fixture)).toContain('seguirá activo');
    expect(link(fixture, 'Iniciar sesión')?.getAttribute('href')).toBe('/login');
  });

  it('unlinks on this phone and goes on to the server screen', async () => {
    const { fixture, bridge, navigate } = await render();
    await click(fixture, 'Desvincular solo en este móvil');
    expect(bridge.unlink).toHaveBeenCalledWith({ mode: 'local' });
    expect(navigate).toHaveBeenCalledWith(['/setup/server'], { state: { unlinked: true } });
  });

  it('stays when the native confirmation is cancelled', async () => {
    const { fixture, bridge, navigate } = await render();
    bridge.unlink.mockRejectedValueOnce(bridgeFailure('cancelled_by_user'));
    await click(fixture, 'Desvincular solo en este móvil');
    expect(content(fixture)).toContain('Cancelado: no se ha cambiado nada');
    expect(button(fixture, 'Desvincular solo en este móvil')!.disabled).toBe(false);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('says the phone is not linked', async () => {
    const { fixture } = await render(phone());
    expect(content(fixture)).toContain('Este móvil no está vinculado');
    expect(button(fixture, 'Desvincular solo en este móvil')).toBeUndefined();
    expect(link(fixture, 'Configurar el servidor')?.getAttribute('href')).toBe('/setup/server');
  });

  it('still offers to unlink when the status cannot be read', async () => {
    const { fixture } = await render(linkedPhone(), async () => Promise.reject(bridgeFailure('network')));
    expect(button(fixture, 'Desvincular solo en este móvil')).toBeDefined();
  });
});
