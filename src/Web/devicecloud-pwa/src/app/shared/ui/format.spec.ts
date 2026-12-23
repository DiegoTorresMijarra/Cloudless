import { formatBytes, formatDateTime } from './format';

describe('format (es)', () => {
  it.each([
    [0, '0 B'],
    [1023, '1023 B'],
    [1024, '1 KB'],
    [1536, '1,5 KB'],
    [1073741824, '1 GB'],
    [1649267441664, '1,5 TB'],
  ])('formats %i bytes', (bytes, expected) => {
    expect(formatBytes(bytes)).toBe(expected);
  });

  it('formats an instant with the Spanish month and time', () => {
    expect(formatDateTime(new Date(2026, 2, 5, 9, 7))).toBe('5 mar 2026, 9:07');
  });
});
