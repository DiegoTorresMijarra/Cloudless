import { cleanDeviceName, pluginDeviceName } from './device-name';

describe('the Device name as the phone keeps it (app-android.md section 8.1)', () => {
  it.each([
    ['  Pixel  de  Lucía ', 'Pixel de Lucía'],
    ['Pixel de “Lucía” «casa» "1"', 'Pixel de Lucía casa 1'],
    ['a\u200Bb\u3164c', 'a b c'],
    ['\u0301«»', ''],
  ])('cleans %j', (typed, kept) => {
    expect(cleanDeviceName(typed)).toBe(kept);
  });

  it('cuts at 60 characters, not UTF-16 units, as the plugin does', () => {
    expect(pluginDeviceName('😀'.repeat(60))).toBe('😀'.repeat(60));
    expect(pluginDeviceName('x'.repeat(61))).toBe(`${'x'.repeat(59)}…`);
  });
});
