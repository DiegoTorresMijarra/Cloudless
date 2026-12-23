import { SettingKind, ValueSchema } from '../../../shared/api/settings-api';
import { Draft, formatValue, parseDraft, toDraft } from './setting-values';

const schema = (min: unknown = null, max: unknown = null, nullable = false): ValueSchema => ({ min, max, nullable });
const edit = (kind: SettingKind, value: unknown, changes: Partial<Draft>): Draft => ({ ...toDraft(kind, value), ...changes });
const MiB = 1024 * 1024;

describe('setting values (issue 0167)', () => {
  it.each([
    [10 * 1024 * MiB, '10', 'GB'],
    [64 * MiB, '64', 'MB'],
    [1536, '1536', 'B'],
    [1_500_000_001, '1500000001', 'B'],
    [0, '0', 'B'],
  ])('shows %i bytes in the largest unit that keeps it exact', (bytes, text, unit) => {
    expect(toDraft('Bytes', bytes)).toMatchObject({ text, unit });
  });

  it.each([
    ['P1D', '1', 'd'],
    ['PT15M', '15', 'm'],
    ['P1DT1H', '25', 'h'],
    ['PT1M30S', '90', 's'],
    ['PT0.5S', '0,5', 's'],
  ])('shows the duration %s in the largest unit that keeps it exact', (iso, text, unit) => {
    expect(toDraft('Duration', iso)).toMatchObject({ text, unit });
  });

  it('converts a size with its unit to exact bytes, with decimal comma', () => {
    expect(parseDraft('Bytes', schema(), edit('Bytes', 64 * MiB, { text: '1,5', unit: 'GB' }), 64 * MiB)).toEqual({ ok: true, value: 1536 * MiB });
    expect(parseDraft('Bytes', schema(), edit('Bytes', 0, { text: '32', unit: 'MB' }), 0)).toEqual({ ok: true, value: 32 * MiB });
  });

  it('converts a duration with its unit to ISO 8601', () => {
    expect(parseDraft('Duration', schema(), edit('Duration', 'PT15M', { text: '90' }), 'PT15M')).toEqual({ ok: true, value: 'PT1H30M' });
    expect(parseDraft('Duration', schema(), edit('Duration', 'PT15M', { text: '2', unit: 'd' }), 'PT15M')).toEqual({ ok: true, value: 'P2D' });
  });

  it('sends the original value, without rounding, when it was not touched', () => {
    for (const [kind, value] of [['Bytes', 1_500_000_001], ['Duration', 'PT0.1234567S'], ['Integer', 30]] as const) {
      expect(parseDraft(kind, schema(), toDraft(kind, value), value)).toEqual({ ok: true, value });
    }
  });

  it.each([
    ['Integer', '1,5'],
    ['Integer', 'abc'],
    ['Integer', ''],
    ['Percent', '12.5'],
    ['Bytes', '1.000'],
  ] as const)('rejects «%s» "%s" without sending it', (kind, text) => {
    expect(parseDraft(kind, schema(), edit(kind, 1, { text }), 1).ok).toBe(false);
  });

  it('rejects bytes that would not be a whole number of bytes', () => {
    expect(parseDraft('Bytes', schema(), edit('Bytes', 1, { text: '0,1', unit: 'KB' }), 1).ok).toBe(false);
  });

  it('takes the range from the schema and says it in the units of the user', () => {
    const range = schema(MiB, 512 * MiB);
    const big = parseDraft('Bytes', range, edit('Bytes', 64 * MiB, { text: '20', unit: 'GB' }), 64 * MiB);
    expect(big).toEqual({ ok: false, error: 'El valor debe estar entre 1 MB y 512 MB' });
    expect(parseDraft('Integer', schema(1, 3650), edit('Integer', 30, { text: '0' }), 30)).toEqual({ ok: false, error: 'El valor debe estar entre 1 y 3650' });
    expect(parseDraft('Duration', schema('PT1M', 'P1D'), edit('Duration', 'PT15M', { text: '2', unit: 'd' }), 'PT15M')).toEqual({
      ok: false,
      error: 'El valor debe estar entre 1 minuto y 1 día',
    });
    expect(parseDraft('Percent', schema(), edit('Percent', 20, { text: '101' }), 20)).toEqual({ ok: false, error: 'El valor debe estar entre 0 % y 100 %' });
    expect(parseDraft('Bytes', schema(0), edit('Bytes', 1, { text: '2' }), 1)).toEqual({ ok: true, value: 2 });
  });

  it('gives null for «Sin límite» only when the schema allows it', () => {
    const none = edit('Integer', 5, { none: true, text: '' });
    expect(parseDraft('Integer', schema(1, 10, true), none, 5)).toEqual({ ok: true, value: null });
    expect(parseDraft('Integer', schema(1, 10, false), none, 5).ok).toBe(false);
  });

  it('gives the state of a switch', () => {
    expect(parseDraft('Boolean', schema(), edit('Boolean', false, { checked: true }), false)).toEqual({ ok: true, value: true });
  });

  it.each([
    ['Bytes', 10 * 1024 * MiB, '10 GB'],
    ['Bytes', null, 'Sin límite'],
    ['Duration', 'PT15M', '15 minutos'],
    ['Duration', 'P1D', '1 día'],
    ['Percent', 20, '20 %'],
    ['Boolean', false, 'No'],
    ['Integer', 30, '30'],
  ] as const)('formats %s %s', (kind, value, text) => {
    expect(formatValue(kind, value)).toBe(text);
  });
});
