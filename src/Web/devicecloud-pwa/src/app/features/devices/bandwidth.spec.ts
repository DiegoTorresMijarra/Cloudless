import { mbitText, parseMbit, PRESETS, BYTES_PER_MBIT } from './bandwidth';

describe('upload limit conversion (issue 0211)', () => {
  it('sends the presets as exact bytes per second', () => {
    expect(PRESETS.map((mbit) => parseMbit(`${mbit}`))).toEqual(
      [125000, 250000, 625000, 1250000, 2500000, 6250000].map((bytes) => ({ bytes })),
    );
    expect(BYTES_PER_MBIT).toBe(125000);
  });

  it.each([
    ['3', 375000],
    [' 2,5 ', 312500],
    ['2.5', 312500],
    ['0,524288', 65536],
    ['8589,934592', 1073741824],
    ['1,000001', 125000],
  ])('converts %s Mbit/s to %s', (typed, bytes) => {
    expect(parseMbit(typed)).toEqual({ bytes });
  });

  it.each([
    ['', 'format'],
    ['abc', 'format'],
    ['-3', 'format'],
    ['1e3', 'format'],
    ['1.000,5', 'format'],
    ['0', 'below'],
    ['0,1', 'below'],
    ['0,524', 'below'],
    ['8590', 'above'],
  ])('rejects %j as %s', (typed, error) => {
    expect(parseMbit(typed)).toEqual({ error });
  });

  it.each([
    [1250000, '10'],
    [312500, '2,5'],
    [65536, '0,524288'],
    [1073741824, '8589,934592'],
  ])('writes %s bytes per second as %s Mbit/s, without losing precision', (bytes, typed) => {
    expect(mbitText(bytes)).toBe(typed);
    expect(parseMbit(mbitText(bytes))).toEqual({ bytes });
  });
});
