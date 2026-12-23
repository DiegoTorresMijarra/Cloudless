import { DeviceStatus, DeviceSummary } from '../../shared/api/device-api';
import { canForceRelink, canRelink, canRename, canRevoke, deadlineOf, formatRemaining, relinkPending } from './device-rules';

const device = (status: DeviceStatus, name = 'Portátil'): DeviceSummary => ({
  id: name,
  userId: 'u1',
  name,
  platform: 'linux',
  status,
  linkedAt: '2026-11-01T10:00:00Z',
  relinkedAt: null,
  lastSeenAt: null,
  revokedAt: status === 'revoked' ? '2026-11-02T10:00:00Z' : null,
});

describe('device rules (issue 0037)', () => {
  it.each([
    ['active', false, true, true],
    ['relink_required', true, true, true],
    ['revoked', false, false, false],
  ] as const)('a Device in %s: relink %s, revoke %s, rename %s', (status, relink, revoke, rename) => {
    expect(canRelink(device(status))).toBe(relink);
    expect(canRevoke(device(status))).toBe(revoke);
    expect(canRename(device(status))).toBe(rename);
  });

  it.each([
    ['active', true],
    ['relink_required', false],
    ['revoked', false],
  ] as const)('a Device in %s offers «Este equipo no llegó a conectarse»: %s (issue 0135)', (status, allowed) => {
    expect(canForceRelink(device(status))).toBe(allowed);
  });

  it('lists the Devices pending relink, to warn before linking a new one', () => {
    const list = [device('active', 'A'), device('relink_required', 'B'), device('revoked', 'C'), device('relink_required', 'D')];
    expect(relinkPending(list).map((d) => d.name)).toEqual(['B', 'D']);
  });
});

describe('countdown of a link code', () => {
  const at = (iso: string) => Date.parse(iso);

  it('measures the lifetime from the Date of the server, not from the local clock', () => {
    // The local clock is 7 minutes ahead: the code still has 10 minutes from now.
    const localNow = at('2026-12-01T10:07:00Z');
    const deadline = deadlineOf({ expiresAt: '2026-12-01T10:10:00Z', serverDate: 'Tue, 01 Dec 2026 10:00:00 GMT' }, localNow);
    expect(deadline - localNow).toBe(10 * 60_000);
  });

  it('falls back to the local clock without a Date header', () => {
    const localNow = at('2026-12-01T10:00:00Z');
    expect(deadlineOf({ expiresAt: '2026-12-01T10:10:00Z', serverDate: null }, localNow)).toBe(at('2026-12-01T10:10:00Z'));
  });

  it.each([
    [600_000, '10:00'],
    [599_001, '9:59'],
    [61_000, '1:01'],
    [999, '0:00'],
    [0, '0:00'],
    [-5_000, '0:00'],
  ])('shows %i ms as %s', (ms, shown) => {
    expect(formatRemaining(ms)).toBe(shown);
  });
});
