import { originText, outOfRange, parseLimit, readPolicy, shrinkConfirmation } from './versioning-policy';

describe('versioning policy', () => {
  it('reads a limit: empty is no limit, only whole numbers are read', () => {
    expect(parseLimit(' 12 ')).toBe(12);
    expect(parseLimit('')).toBeNull();
    for (const text of ['-1', '1,5', '1e3', 'diez', '1234567890']) expect(parseLimit(text)).toBeUndefined();
  });

  it('knows the ranges', () => {
    expect([outOfRange('0', 1000), outOfRange('1', 1000), outOfRange('1000', 1000), outOfRange('5000', 1000), outOfRange('', 1000)]).toEqual([true, false, false, true, false]);
  });

  it('builds the policy of the form, leaving the ranges to the server', () => {
    expect(readPolicy({ enabled: true, maxVersions: '5000', maxAgeDays: '' })).toEqual({ enabled: true, maxVersions: 5000, maxAgeDays: null });
    expect(readPolicy({ enabled: true, maxVersions: 'x', maxAgeDays: '' })).toBeUndefined();
  });

  it('says where the effective policy comes from, naming only what the path lets see', () => {
    const path = [{ id: 'root', name: 'Lucía' }, { id: 'docs', name: 'Docs' }, { id: 'sub', name: 'Sub' }];
    expect(originText('docs', 'docs', true, path.slice(0, 2))).toBe('Propia de esta carpeta');
    expect(originText('sub', 'docs', false, path)).toBe('Heredada de «Docs»');
    expect(originText('sub', 'gone', false, path)).toBe('Heredada de una carpeta superior');
    expect(originText('sub', null, false, path)).toBe('Heredada del Espacio');
    expect(originText('sub', null, false, [{ hidden: true }, path[2]])).toBe('Heredada del Espacio o de una carpeta superior que no puedes ver');
  });

  it('asks to confirm with the number of the server', () => {
    expect(shrinkConfirmation(12).message).toBe('Se eliminarán 12 Versiones en la próxima pasada');
    expect(shrinkConfirmation(1).message).toBe('Se eliminará 1 Versión en la próxima pasada');
  });

  it('does not say that 0 Versiones are deleted when the server confirms a stricter policy with nothing to lose', () => {
    expect(shrinkConfirmation(0).message).toBe('Ahora no se elimina ninguna Versión, pero desde ahora se conservará menos historial');
  });
});
