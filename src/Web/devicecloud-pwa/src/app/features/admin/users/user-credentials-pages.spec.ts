import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { DeviceSummary } from '../../../shared/api/device-api';
import { TokenSummary } from '../../../shared/api/token-api';
import { UserDetail } from '../../../shared/api/user-admin-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { settle, text } from '../../form-testing';
import { UserDevicesPage } from './user-devices-page';
import { UserTokensPage } from './user-tokens-page';

const lucia: UserDetail = {
  id: 'u1',
  userName: 'lucia',
  displayName: 'Lucía García',
  role: 'user',
  status: 'active',
  locked: false,
  lockoutEndsAt: null,
  createdAt: '2026-11-01T10:00:00Z',
  activatedAt: '2026-11-02T10:00:00Z',
  createdByUserId: 's1',
  activeDevices: 1,
  activeTokens: 1,
};

const device = (over: Partial<DeviceSummary> = {}): DeviceSummary => ({
  id: 'd1',
  userId: 'u1',
  name: 'Portátil',
  platform: 'linux',
  status: 'relink_required',
  linkedAt: '2026-11-01T10:00:00Z',
  relinkedAt: null,
  lastSeenAt: null,
  revokedAt: null,
  ...over,
});

const token = (over: Partial<TokenSummary> = {}): TokenSummary => ({
  id: 't1',
  name: 'Copias',
  kind: 'api_key',
  prefix: 'Ab12Cd34Ef56',
  scopeNodeIds: [],
  scopeActions: ['read'],
  createdAt: '2026-11-01T10:00:00Z',
  expiresAt: '2099-01-01T10:00:00Z',
  lastUsedAt: null,
  revokedAt: null,
  ...over,
});

describe('Devices and Tokens of a user, for admin and superadmin (issue 0037)', () => {
  let backend: HttpTestingController;
  let dialogs: { showOneTimeLink: ReturnType<typeof vi.fn>; confirm: ReturnType<typeof vi.fn> };
  let harness: RouterTestingHarness;

  beforeEach(() => {
    dialogs = { showOneTimeLink: vi.fn(async () => undefined), confirm: vi.fn(async () => true) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'admin/users/:id/devices', component: UserDevicesPage },
          { path: 'admin/users/:id/tokens', component: UserTokensPage },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AppDialogs, useValue: dialogs },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const root = () => harness.routeNativeElement as HTMLElement;
  const buttons = () => Array.from(root().querySelectorAll('button')).map((b) => b.textContent?.trim());
  const button = (label: string) => Array.from(root().querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;

  async function openDevices(devices: DeviceSummary[]) {
    harness = await RouterTestingHarness.create('/admin/users/u1/devices');
    backend.expectOne('/api/admin/users/u1').flush(lucia);
    const list = backend.expectOne((r) => r.method === 'GET' && r.url === '/api/devices');
    list.flush(devices);
    await settle(harness.fixture);
    return list;
  }

  it('lists the Devices of the user, revoked included, and only offers to revoke them', async () => {
    const list = await openDevices([device(), device({ id: 'd2', name: 'Móvil', status: 'active' })]);
    expect(list.request.params.get('userId')).toBe('u1');
    expect(list.request.params.get('includeRevoked')).toBe('true');
    expect(text(harness.fixture, 'h1')).toBe('Dispositivos de Lucía García');
    expect(root().querySelectorAll('[data-testid="device-row"]')).toHaveLength(2);
    expect(buttons()).toContain('Revocar');
    for (const label of ['Revincular', 'Vincular dispositivo', 'Renombrar', 'Este equipo no llegó a conectarse']) expect(buttons()).not.toContain(label);
    expect(root().querySelector('a[href="/admin/users/u1"]')).not.toBeNull();
  });

  it('revokes a Device of the user after confirming', async () => {
    await openDevices([device({ status: 'active' })]);
    button('Revocar').click();
    await settle(harness.fixture);
    backend.expectOne((r) => r.method === 'POST' && r.url === '/api/devices/d1/revoke').flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    backend.expectOne((r) => r.url === '/api/devices').flush([device({ status: 'revoked', revokedAt: '2026-12-01T10:00:00Z' })]);
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="status"].dc-status')).toBe('Dispositivo revocado');
    expect(buttons()).not.toContain('Revocar');
  });

  it('shows the error when the server refuses the listing', async () => {
    harness = await RouterTestingHarness.create('/admin/users/u1/devices');
    backend.expectOne('/api/admin/users/u1').flush(lucia);
    backend.expectOne((r) => r.url === '/api/devices').flush({ code: 'user_not_manageable' }, { status: 403, statusText: 'Forbidden' });
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('No puedes gestionar esta cuenta');
  });

  it('lists the Tokens of the user and revokes one after confirming', async () => {
    harness = await RouterTestingHarness.create('/admin/users/u1/tokens');
    backend.expectOne('/api/admin/users/u1').flush(lucia);
    const list = backend.expectOne((r) => r.method === 'GET' && r.url === '/api/tokens');
    expect(list.request.params.get('ownerId')).toBe('u1');
    expect(list.request.params.get('includeRevoked')).toBe('true');
    list.flush([token()]);
    await settle(harness.fixture);
    expect(text(harness.fixture, 'h1')).toBe('Tokens de Lucía García');
    expect(text(harness.fixture, '[data-testid="token-prefix"]')).toBe('dc_ak_Ab12Cd34Ef56_…');
    expect(root().querySelector('form')).toBeNull();

    button('Revocar').click();
    await settle(harness.fixture);
    backend.expectOne((r) => r.method === 'POST' && r.url === '/api/tokens/t1/revoke').flush(null, { status: 204, statusText: 'No Content' });
    await settle(harness.fixture);
    backend.expectOne((r) => r.url === '/api/tokens').flush([token({ revokedAt: '2026-12-01T10:00:00Z' })]);
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid="token-status"]')).toBe('Revocado');
  });

  it('shows the out-of-band approval of an AI Token without offering to change it (issue 0301)', async () => {
    harness = await RouterTestingHarness.create('/admin/users/u1/tokens');
    backend.expectOne('/api/admin/users/u1').flush(lucia);
    backend.expectOne((r) => r.url === '/api/tokens').flush([token({ kind: 'ai', requireOutOfBandApproval: true })]);
    await settle(harness.fixture);
    expect(text(harness.fixture, '[data-testid="token-approval"]')).toBe('Aprobación fuera de banda');
    expect(Array.from(root().querySelectorAll('[data-testid="token-row"] button')).map((b) => b.textContent?.trim())).toEqual(['Revocar']);
  });
});
