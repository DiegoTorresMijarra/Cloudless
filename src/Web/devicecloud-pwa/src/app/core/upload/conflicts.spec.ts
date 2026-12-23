import { Decision, applyToAll, optionsFor, policyOf } from './conflicts';

describe('conflict decisions (issue 0159, pwa.md section 5.1)', () => {
  it.each([
    ['file', ['addVersion', 'keepBoth', 'skip']],
    ['folder', ['keepBoth', 'skip']],
    ['exists_hidden', ['keepBoth', 'skip']],
    // A folder of the path is a file: the server cannot create it under any policy (storage.md section 12.6).
    ['blocked', ['skip']],
  ] as const)('offers for %s: %j, the first by default', (status, options) => {
    expect(optionsFor(status)).toEqual(options);
  });

  it('registers each decision with its policy', () => {
    expect([policyOf('addVersion'), policyOf('keepBoth')]).toEqual(['AddVersion', 'CreateWithSuffix']);
  });

  it.each([
    ['addVersion', [[1, 'skip'], [0, 'addVersion']]],
    ['keepBoth', [[1, 'skip'], [0, 'keepBoth'], [2, 'keepBoth'], [3, 'keepBoth']]],
    ['skip', [[1, 'skip'], [0, 'skip'], [2, 'skip'], [3, 'skip'], [4, 'skip']]],
  ] as const)('applies %s to all only where it is admitted, keeping what was decided', (all, expected) => {
    const decisions = new Map<number, Decision>([[1, 'skip']]);

    applyToAll(['file', 'file', 'folder', 'exists_hidden', 'blocked'], decisions, all);

    expect([...decisions]).toEqual(expected);
  });
});
