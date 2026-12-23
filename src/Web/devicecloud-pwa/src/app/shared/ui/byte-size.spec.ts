import { splitBytes, toBytes } from './byte-size';
import { formatBytes } from './format';

describe('byte sizes of a form (units of 1024, like formatBytes)', () => {
  it('reads «50 GB» as 50 × 1024³ bytes, with a decimal comma or point', () => {
    expect(toBytes('50', 'GB')).toBe(53_687_091_200);
    expect(toBytes(' 1,5 ', 'TB')).toBe(1_649_267_441_664);
    expect(toBytes('1.5', 'MB')).toBe(1_572_864);
    expect(formatBytes(toBytes('50', 'GB')!)).toBe('50 GB');
  });

  it('takes an empty field as «no limit» and rejects what is not a size', () => {
    expect(toBytes('  ', 'GB')).toBeNull();
    for (const bad of ['-1', 'abc', '1e3', '50 GB', '99999999999']) expect(toBytes(bad, 'TB'), bad).toBeUndefined();
  });

  it('rejects a dot before exactly three digits: «1.500» reads as 1500 in Spanish', () => {
    expect(toBytes('1.500', 'GB')).toBeUndefined();
    expect(toBytes(' 12.000 ', 'MB')).toBeUndefined();
    expect(toBytes('1,125', 'GB')).toBe(1_207_959_552);
    expect(toBytes('1.5', 'GB')).toBe(1_610_612_736);
    expect(toBytes('1.1250', 'GB')).toBe(1_207_959_552);
  });

  it('shows bytes in the largest unit that fits', () => {
    expect(splitBytes(53_687_091_200)).toEqual({ value: '50', unit: 'GB' });
    expect(splitBytes(1_649_267_441_664)).toEqual({ value: '1,5', unit: 'TB' });
    expect(splitBytes(1)).toEqual({ value: '0', unit: 'MB' });
    expect(splitBytes(1_234_567_890)).toEqual({ value: '1,15', unit: 'GB' });
  });
});
