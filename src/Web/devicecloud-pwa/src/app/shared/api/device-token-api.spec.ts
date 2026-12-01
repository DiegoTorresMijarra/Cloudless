import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { DeviceApi } from './device-api';
import { TokenApi } from './token-api';

describe('DeviceApi and TokenApi (identity.md sections 10.5 and 10.6)', () => {
  let devices: DeviceApi;
  let tokens: TokenApi;
  let backend: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    devices = TestBed.inject(DeviceApi);
    tokens = TestBed.inject(TokenApi);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const seen = () =>
    backend
      .match(() => true)
      .map((r) => `${r.request.method} ${r.request.urlWithParams} ${r.request.body === null ? '' : JSON.stringify(r.request.body)}`.trim());

  it('uses the routes and bodies of the Device operations, with encoded ids', () => {
    devices.list().subscribe();
    devices.list({ userId: 'u1', includeRevoked: true }).subscribe();
    devices.issueLinkCode().subscribe();
    devices.issueLinkCode('d1').subscribe();
    devices.rename('d/1', 'Portátil').subscribe();
    devices.revoke('d1').subscribe();
    expect(seen()).toEqual([
      'GET /api/devices',
      'GET /api/devices?userId=u1&includeRevoked=true',
      'POST /api/devices/link-codes {}',
      'POST /api/devices/link-codes {"deviceId":"d1"}',
      'PATCH /api/devices/d%2F1 {"name":"Portátil"}',
      'POST /api/devices/d1/revoke',
    ]);
  });

  it('returns the link code with the Date of the server response, to count down without trusting the local clock', async () => {
    const issued = firstValueFrom(devices.issueLinkCode());
    backend
      .expectOne('/api/devices/link-codes')
      .flush(
        { code: 'ABCD-EF12', expiresAt: '2026-12-01T10:10:00Z', deviceId: null },
        { status: 201, statusText: 'Created', headers: { Date: 'Tue, 01 Dec 2026 10:00:00 GMT' } },
      );
    expect(await issued).toEqual({
      code: 'ABCD-EF12',
      expiresAt: '2026-12-01T10:10:00Z',
      deviceId: null,
      serverDate: 'Tue, 01 Dec 2026 10:00:00 GMT',
    });
  });

  it('uses the routes and bodies of the Token operations', () => {
    tokens.list().subscribe();
    tokens.list({ ownerId: 'u1', includeRevoked: true }).subscribe();
    tokens
      .issue({ name: 'Copias', kind: 'api_key', scopeNodeIds: ['n1'], scopeActions: ['read'], expiresAt: '2026-12-31T10:00:00.000Z' })
      .subscribe();
    tokens.revoke('t/1').subscribe();
    expect(seen()).toEqual([
      'GET /api/tokens',
      'GET /api/tokens?ownerId=u1&includeRevoked=true',
      'POST /api/tokens {"name":"Copias","kind":"api_key","scopeNodeIds":["n1"],"scopeActions":["read"],"expiresAt":"2026-12-31T10:00:00.000Z"}',
      'POST /api/tokens/t%2F1/revoke',
    ]);
  });
});
