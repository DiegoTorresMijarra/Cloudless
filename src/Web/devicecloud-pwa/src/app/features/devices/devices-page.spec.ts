import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { Me } from '../../shared/api/identity-api';
import { DeviceStatus, DeviceSummary } from '../../shared/api/device-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { settle, text } from '../form-testing';
import { DevicesPage } from './devices-page';

const device = (id: string, name: string, status: DeviceStatus): DeviceSummary => ({
  id,
  userId: 'u1',
  name,
  platform: 'windows',
  status,
  linkedAt: '2026-11-01T10:00:00Z',
  relinkedAt: null,
  lastSeenAt: '2026-11-20T10:00:00Z',
  revokedAt: status === 'revoked' ? '2026-11-21T10:00:00Z' : null,
});

const laptop = device('d1', 'Portátil', 'relink_required');
const desktop = device('d2', 'Sobremesa', 'active');
const old = device('d3', 'Viejo', 'revoked');

const RELINK_WARNING = 'Si sospechas un robo, revoca el Dispositivo en lugar de revincularlo';

const asker: Me = { id: 'u1', userName: 'lucia', displayName: 'Lucía', role: 'user', principalType: 'user' };
const GONE: [string, Me | null][] = [
  ['signs out', null],
  ['is replaced by another person', { id: 'x9', userName: 'eva', displayName: 'Eva', role: 'superadmin', principalType: 'user' }],
];

describe('DevicesPage (/devices, issue 0037)', () => {
  let backend: HttpTestingController;
  let dialogs: { showOneTimeLink: ReturnType<typeof vi.fn>; confirm: ReturnType<typeof vi.fn> };
  let harness: RouterTestingHarness;
  let person: ReturnType<typeof signal<Me | null>>;

  beforeEach(() => {
    person = signal<Me | null>(asker);
    dialogs = { showOneTimeLink: vi.fn(async () => undefined), confirm: vi.fn(async () => true) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'devices', component: DevicesPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: dialogs },
        { provide: AuthService, useValue: { user: person } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const listRequest = () => backend.expectOne((r) => r.method === 'GET' && r.url === '/api/devices');

  async function flushList(devices: DeviceSummary[]): Promise<TestRequest> {
    const request = listRequest();
    request.flush(devices);
    await settle(harness.fixture);
    return request;
  }

  async function open(devices: DeviceSummary[]): Promise<TestRequest> {
    harness = await RouterTestingHarness.create('/devices');
    return flushList(devices);
  }

  const root = () => harness.routeNativeElement as HTMLElement;
  const rows = () => Array.from(root().querySelectorAll<HTMLElement>('[data-testid="device-row"]'));
  const row = (name: string) => rows().find((r) => r.querySelector('[data-testid="device-name"]')?.textContent?.trim() === name)!;
  const buttonsIn = (element: HTMLElement) => Array.from(element.querySelectorAll('button')).map((b) => b.textContent?.trim());
  const buttonIn = (element: HTMLElement, label: string) =>
    Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;
  const pageButton = (label: string) => buttonIn(root(), label);

  async function flushLinkCode(code: string, deviceId: string | null = null): Promise<TestRequest> {
    const request = backend.expectOne((r) => r.method === 'POST' && r.url === '/api/devices/link-codes');
    request.flush(
      { code, expiresAt: new Date(Date.now() + 600_000).toISOString(), deviceId },
      { status: 201, statusText: 'Created', headers: { Date: new Date().toUTCString() } },
    );
    await settle(harness.fixture);
    return request;
  }

  it('links each Device to its Jobs (issue 0169)', async () => {
    await open([desktop]);
    const link = (harness.fixture.nativeElement as HTMLElement).querySelector('[data-testid=device-row] a');
    expect(link?.textContent?.trim()).toBe('Copias');
    expect(link?.getAttribute('href')).toBe('/devices/d2/jobs');
  });

  it('lists own Devices, revoked ones included, with their status', async () => {
    const request = await open([laptop, desktop, old]);
    expect(request.request.params.get('includeRevoked')).toBe('true');
    expect(request.request.params.has('userId')).toBe(false);
    expect(text(harness.fixture, 'h1')).toBe('Dispositivos');
    expect(rows()).toHaveLength(3);
    expect(row('Portátil').querySelector('[data-testid="device-status"]')?.textContent?.trim()).toBe('Pendiente de revincular');
    expect(row('Sobremesa').querySelector('[data-testid="device-status"]')?.textContent?.trim()).toBe('Activo');
    expect(row('Viejo').querySelector('[data-testid="device-status"]')?.textContent?.trim()).toBe('Revocado');
  });

  it('offers Revincular only in relink_required, with the theft warning and the revoke button (Q65)', async () => {
    await open([laptop, desktop, old]);
    expect(buttonsIn(row('Portátil'))).toEqual(expect.arrayContaining(['Revincular', 'Revocar']));
    expect(text(harness.fixture, '[data-testid="relink-warning"]')).toBe(RELINK_WARNING);
    expect(row('Portátil').querySelector('[data-testid="relink-warning"]')).not.toBeNull();
    expect(buttonsIn(row('Sobremesa'))).not.toContain('Revincular');
    expect(buttonsIn(row('Viejo'))).not.toContain('Revincular');
    expect(buttonsIn(row('Viejo'))).not.toContain('Revocar');
    expect(row('Sobremesa').querySelector('[data-testid="relink-warning"]')).toBeNull();
  });

  it.each(GONE)('does not show a link code that arrives once the person who asked %s', async (_how, next) => {
    await open([desktop]);
    pageButton('Vincular un Dispositivo').click();
    const request = backend.expectOne((r) => r.method === 'POST' && r.url === '/api/devices/link-codes');
    person.set(next);
    request.flush({ code: 'ABCD-1234', expiresAt: new Date(Date.now() + 600_000).toISOString(), deviceId: null }, { status: 201, statusText: 'Created' });
    await settle(harness.fixture);
    expect(root().textContent).not.toContain('ABCD-1234');
  });

  it('generates a link code and shows it with its expiry, without a warning when nothing is pending', async () => {
    await open([desktop]);
    pageButton('Vincular dispositivo').click();
    await settle(harness.fixture);
    expect(dialogs.confirm).not.toHaveBeenCalled();
    const request = await flushLinkCode('ABCD-EF12');
    expect(request.request.body).toEqual({});
    expect(text(harness.fixture, '[data-testid="link-code"]')).toBe('ABCD-EF12');
    expect(text(harness.fixture, '[data-testid="link-code-countdown"]')).toContain('Caduca en');
  });

  it('warns to use Revincular before linking with Devices pending relink, and can go on with a normal code', async () => {
    await open([laptop, desktop]);
    pageButton('Vincular dispositivo').click();
    await settle(harness.fixture);
    expect(dialogs.confirm).toHaveBeenCalledTimes(1);
    const warning = dialogs.confirm.mock.calls[0][0] as { message: string; confirmLabel: string };
    expect(warning.message).toContain('Portátil');
    expect(warning.message).toContain('«Revincular»');
    expect(warning.confirmLabel).toBe('Generar un código nuevo');
    const request = await flushLinkCode('ABCD-EF12');
    expect(request.request.body).toEqual({});
    expect(text(harness.fixture, 'app-link-code-panel h2')).toBe('Código de vinculación');
  });

  it('generates nothing if the warning is cancelled', async () => {
    dialogs.confirm.mockResolvedValueOnce(false);
    await open([laptop]);
    pageButton('Vincular dispositivo').click();
    await settle(harness.fixture);
    backend.expectNone('/api/devices/link-codes');
    expect(root().querySelector('[data-testid="link-code"]')).toBeNull();
  });

  it('asks for a relink code of that Device and shows it like the link code (Q34)', async () => {
    await open([laptop, desktop]);
    buttonIn(row('Portátil'), 'Revincular').click();
    await settle(harness.fixture);
    const request = await flushLinkCode('WXYZ-2345', 'd1');
    expect(request.request.body).toEqual({ deviceId: 'd1' });
    expect(text(harness.fixture, 'app-link-code-panel h2')).toBe('Código para revincular «Portátil»');
    expect(text(harness.fixture, '[data-testid="link-code"]')).toBe('WXYZ-2345');
  });

  it('asks for another code of the same kind when the panel offers it', async () => {
    await open([laptop]);
    buttonIn(row('Portátil'), 'Revincular').click();
    await settle(harness.fixture);
    await flushLinkCode('WXYZ-2345', 'd1');
    harness.fixture.debugElement.query((e) => e.name === 'app-link-code-panel').componentInstance.regenerate.emit();
    await settle(harness.fixture);
    const again = await flushLinkCode('JKMN-6789', 'd1');
    expect(again.request.body).toEqual({ deviceId: 'd1' });
    expect(text(harness.fixture, '[data-testid="link-code"]')).toBe('JKMN-6789');
  });

  it('on 409 device_not_relink_required shows the error and refreshes the list', async () => {
    await open([laptop]);
    buttonIn(row('Portátil'), 'Revincular').click();
    await settle(harness.fixture);
    backend
      .expectOne('/api/devices/link-codes')
      .flush({ code: 'device_not_relink_required' }, { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    await flushList([{ ...laptop, status: 'revoked', revokedAt: '2026-12-01T09:00:00Z' }]);
    expect(text(harness.fixture, '[role="alert"]')).toBe('El Dispositivo ya no está pendiente de revincular');
    expect(buttonsIn(row('Portátil'))).not.toContain('Revincular');
    expect(root().querySelector('[data-testid="link-code"]')).toBeNull();
  });

  it('revokes after confirming and hides the relink code of that Device', async () => {
    await open([laptop]);
    buttonIn(row('Portátil'), 'Revincular').click();
    await settle(harness.fixture);
    await flushLinkCode('WXYZ-2345', 'd1');

    buttonIn(row('Portátil'), 'Revocar').click();
    await settle(harness.fixture);
    expect(dialogs.confirm).toHaveBeenCalledWith(expect.objectContaining({ confirmLabel: 'Revocar' }));
    backend.expectOne((r) => r.method === 'POST' && r.url === '/api/devices/d1/revoke').flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    await flushList([{ ...laptop, status: 'revoked' }]);
    expect(text(harness.fixture, '[role="status"].dc-status')).toBe('Dispositivo revocado');
    expect(root().querySelector('[data-testid="link-code"]')).toBeNull();
  });

  it('does not revoke when the confirmation is cancelled', async () => {
    dialogs.confirm.mockResolvedValueOnce(false);
    await open([desktop]);
    buttonIn(row('Sobremesa'), 'Revocar').click();
    await settle(harness.fixture);
    backend.expectNone('/api/devices/d2/revoke');
  });

  describe('«Este equipo no llegó a conectarse» (issue 0135, Q69)', () => {
    const FORCE = 'Este equipo no llegó a conectarse';
    const forceRequest = () => backend.expectOne((r) => r.method === 'POST' && r.url === '/api/devices/d2/force-relink');

    it('is offered only in active Devices', async () => {
      await open([laptop, desktop, old]);
      expect(buttonsIn(row('Sobremesa'))).toContain(FORCE);
      expect(buttonsIn(row('Portátil'))).not.toContain(FORCE);
      expect(buttonsIn(row('Viejo'))).not.toContain(FORCE);
    });

    it('after confirming, forces the relink without a body and the row shows Revincular', async () => {
      await open([laptop, desktop, old]);
      buttonIn(row('Sobremesa'), FORCE).click();
      await settle(harness.fixture);
      expect(dialogs.confirm).toHaveBeenCalledTimes(1);
      const asked = dialogs.confirm.mock.calls[0][0] as { title: string; message: string; confirmLabel: string };
      expect(asked.title).toContain('Sobremesa');
      expect(asked.message).toContain('dejará de funcionar hasta que lo revincules');
      expect(asked.confirmLabel).toBe('Pasar a pendiente de revincular');
      const request = forceRequest();
      expect(request.request.body).toBeNull();
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle(harness.fixture);
      await flushList([laptop, { ...desktop, status: 'relink_required' }, old]);
      expect(text(harness.fixture, '[role="status"].dc-status')).toBe('«Sobremesa» está pendiente de revincular');
      expect(row('Sobremesa').querySelector('[data-testid="device-status"]')?.textContent?.trim()).toBe('Pendiente de revincular');
      expect(buttonsIn(row('Sobremesa'))).toContain('Revincular');
      expect(buttonsIn(row('Sobremesa'))).not.toContain(FORCE);
    });

    it('does nothing when the confirmation is cancelled', async () => {
      dialogs.confirm.mockResolvedValueOnce(false);
      await open([desktop]);
      buttonIn(row('Sobremesa'), FORCE).click();
      await settle(harness.fixture);
      backend.expectNone('/api/devices/d2/force-relink');
    });

    it('on 409 device_not_active shows the error and refreshes the list', async () => {
      await open([desktop]);
      buttonIn(row('Sobremesa'), FORCE).click();
      await settle(harness.fixture);
      forceRequest().flush({ code: 'device_not_active' }, { status: 409, statusText: 'Conflict' });
      await settle(harness.fixture);
      await flushList([{ ...desktop, status: 'revoked', revokedAt: '2026-12-01T09:00:00Z' }]);
      expect(text(harness.fixture, '[role="alert"]')).toBe('El Dispositivo ya no está activo');
      expect(buttonsIn(row('Sobremesa'))).not.toContain(FORCE);
    });
  });

  it('renames a Device', async () => {
    await open([desktop]);
    buttonIn(row('Sobremesa'), 'Renombrar').click();
    await settle(harness.fixture);
    const input = row('Sobremesa').querySelector<HTMLInputElement>('input')!;
    expect(input.value).toBe('Sobremesa');
    input.value = '  Torre del salón ';
    input.dispatchEvent(new Event('input'));
    buttonIn(row('Sobremesa'), 'Guardar el nombre').click();
    await settle(harness.fixture);
    const patch = backend.expectOne((r) => r.method === 'PATCH' && r.url === '/api/devices/d2');
    expect(patch.request.body).toEqual({ name: 'Torre del salón' });
    patch.flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    await flushList([{ ...desktop, name: 'Torre del salón' }]);
    expect(text(harness.fixture, '[role="status"].dc-status')).toBe('Dispositivo renombrado');
    expect(row('Torre del salón')).toBeTruthy();
  });

  it('refreshes the list on demand', async () => {
    await open([]);
    expect(text(harness.fixture, '[data-testid="devices-empty"]')).toBe('Todavía no tienes Dispositivos vinculados.');
    pageButton('Actualizar la lista').click();
    await settle(harness.fixture);
    await flushList([desktop]);
    expect(rows()).toHaveLength(1);
  });
});
