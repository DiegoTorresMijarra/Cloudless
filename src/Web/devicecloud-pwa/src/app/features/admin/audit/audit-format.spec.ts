import { detailPairs } from './audit-format';

describe('audit details as key and value (issue 0166)', () => {
  it('keeps HTML as the literal text', () => {
    expect(detailPairs({ name: '<img src=x onerror=alert(1)>' })).toEqual([['name', '<img src=x onerror=alert(1)>']]);
  });

  it('flattens nested objects and lists, and names nulls and empty values', () => {
    const details = { a: { b: 1, c: [true, { d: null }] }, e: '', f: {}, g: [] };
    expect(detailPairs(details)).toEqual([
      ['a.b', '1'], ['a.c[0]', 'true'], ['a.c[1].d', 'null'], ['e', '""'], ['f', '{}'], ['g', '[]'],
    ]);
  });

  it('shows a value that is not an object as one pair, and nothing without details', () => {
    expect(detailPairs('suelto')).toEqual([['valor', 'suelto']]);
    expect(detailPairs(null)).toEqual([]);
    expect(detailPairs(undefined)).toEqual([]);
  });

  it('writes what is nested too deep as JSON, and never cuts a long text', () => {
    let deep: unknown = 1;
    for (let i = 0; i < 20; i++) deep = { k: deep };
    const [[key, value]] = detailPairs(deep);
    expect(key.split('.').length).toBeLessThan(10);
    expect(value).toContain('{"k":');
    const long = 'x'.repeat(5000);
    expect(detailPairs({ long })).toEqual([['long', long]]);
  });
});
