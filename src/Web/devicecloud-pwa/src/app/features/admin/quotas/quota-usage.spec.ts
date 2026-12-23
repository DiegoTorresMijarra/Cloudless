import { usageView } from './quota-usage';

describe('usageView (quota bars)', () => {
  it('has no percentage without a quota', () => {
    expect(usageView(500, 100, null)).toEqual({ percent: null, committedPercent: null, level: 'none' });
  });

  it('counts the reserved bytes apart from the used ones', () => {
    expect(usageView(240, 60, 1000)).toEqual({ percent: 24, committedPercent: 30, level: 'ok' });
  });

  it('warns from 80 % of used bytes and never rounds up to the threshold', () => {
    expect(usageView(799, 0, 1000)).toMatchObject({ percent: 79, level: 'ok' });
    expect(usageView(800, 0, 1000)).toMatchObject({ percent: 80, level: 'warning' });
    expect(usageView(999, 0, 1000)).toMatchObject({ percent: 99, level: 'warning' });
    expect(usageView(1000, 0, 1000)).toMatchObject({ percent: 100, level: 'full' });
  });

  it('goes over 100 % when a quota was lowered below the usage', () => {
    expect(usageView(1500, 0, 1000)).toMatchObject({ percent: 150, level: 'full' });
  });

  it('does not divide by a quota of zero', () => {
    expect(usageView(0, 0, 0)).toEqual({ percent: 0, committedPercent: 0, level: 'ok' });
    expect(usageView(10, 0, 0)).toEqual({ percent: 100, committedPercent: 100, level: 'full' });
  });
});
