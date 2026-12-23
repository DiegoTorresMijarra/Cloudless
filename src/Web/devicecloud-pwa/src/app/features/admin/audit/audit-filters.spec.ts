import { convertToParamMap } from '@angular/router';
import { auditRequest, filterParams, filtersFromParams } from './audit-filters';

declare const process: { env: Record<string, string | undefined> };

describe('audit filters (issue 0166)', () => {
  const zone = process.env['TZ'];
  beforeAll(() => (process.env['TZ'] = 'Europe/Madrid'));
  afterAll(() => {
    if (zone === undefined) delete process.env['TZ'];
    else process.env['TZ'] = zone;
  });

  it('reads only the filters of the URL, trimmed and without the empty ones', () => {
    const params = convertToParamMap({ action: ' storage.* ', outcome: '', cursor: 'abc', limit: '500', nodeId: 'n1', other: 'x' });
    expect(filtersFromParams(params)).toEqual({ action: 'storage.*', nodeId: 'n1' });
  });

  it('writes to the URL only the filters that have a value', () => {
    expect(filterParams({ action: ' a.b ', to: '', spaceId: 's1' })).toEqual({ action: 'a.b', spaceId: 's1' });
  });

  it('sends every filter with the name of the server', () => {
    const filters = {
      action: 'storage.*', principalType: 'User', principalId: 'p', nodeId: 'n', spaceId: 's',
      targetId: 't', targetCreatedBy: 'c', outcome: 'Denied',
    };
    expect(auditRequest(filters, true)).toEqual(filters);
  });

  it('turns local days into instants, with the whole last day', () => {
    expect(auditRequest({ from: '2026-01-15', to: '2026-01-15' }, true)).toEqual({
      from: '2026-01-14T23:00:00.000Z',
      to: '2026-01-15T22:59:59.999999Z',
    });
  });

  it('keeps the hours of the days that change the clock', () => {
    // 29 March 2026 has 23 hours in Madrid and 25 October 2026 has 25.
    expect(auditRequest({ from: '2026-03-29', to: '2026-03-29' }, true)).toEqual({
      from: '2026-03-28T23:00:00.000Z',
      to: '2026-03-29T21:59:59.999999Z',
    });
    expect(auditRequest({ from: '2026-10-25', to: '2026-10-25' }, true)).toEqual({
      from: '2026-10-24T22:00:00.000Z',
      to: '2026-10-25T22:59:59.999999Z',
    });
  });

  it('leaves a date it does not understand for the server to reject', () => {
    expect(auditRequest({ from: 'ayer', to: '2026-02-30' }, true)).toEqual({ from: 'ayer', to: '2026-02-30' });
  });

  it('does not send the filter of the superadmin for an admin', () => {
    expect(auditRequest({ targetCreatedBy: 'c', action: 'a' }, false)).toEqual({ action: 'a' });
  });
});
