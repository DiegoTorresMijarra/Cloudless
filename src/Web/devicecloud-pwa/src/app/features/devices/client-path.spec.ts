import { clientPathProblem } from './client-path';

interface PathCase {
  readonly platform: string;
  readonly path: string;
  readonly result: 'valid' | 'invalid';
  readonly reason: string | null;
}

interface Fs {
  readFileSync(path: string, encoding: 'utf8'): string;
}

declare const process: { cwd(): string };

/** The table is shared with the server tests (issue 0148): read, never copied. A variable specifier keeps the bundler out. */
async function sharedCases(): Promise<PathCase[]> {
  const module = 'node:fs';
  const fs = (await import(/* @vite-ignore */ module)) as Fs;
  return JSON.parse(fs.readFileSync(`${process.cwd()}/../../../tests/TestData/client-path-cases.json`, 'utf8')) as PathCase[];
}

describe('clientPathProblem (Q100, issue 0169)', () => {
  it('agrees with every case of the shared table', async () => {
    const cases = await sharedCases();
    expect(cases.length).toBeGreaterThan(10);

    const disagreements = cases
      .map((c) => ({ ...c, got: clientPathProblem(c.path, c.platform.toLowerCase()) }))
      .filter((c) => c.got !== (c.result === 'valid' ? null : c.reason));

    expect(disagreements).toEqual([]);
  });
});
