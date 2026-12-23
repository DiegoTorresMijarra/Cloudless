import { SETTING_TEXTS } from './setting-texts';

/** Keys declared by the catalogs of the server, read from its sources: a new one without a translation fails here. */
async function serverKeys(): Promise<string[]> {
  const name = 'node:fs';
  const fs = await import(/* @vite-ignore */ name);
  const modules = '../../Server/Modules';
  const keys: string[] = [];
  for (const path of fs.readdirSync(modules, { recursive: true }) as string[]) {
    if (!/Settings[\\/]\w+SettingCatalog\.cs$/.test(path)) continue;
    const source = fs.readFileSync(`${modules}/${path}`, 'utf8') as string;
    const module = /const string Module = "(\w+)"/.exec(source)![1];
    for (const [, key] of source.matchAll(/(?:\(Module, "|\{Module\}:)([\w:]+)"/g)) keys.push(`${module}:${key}`);
  }
  return keys.sort();
}

describe('setting texts (issue 0167)', () => {
  it('has a readable name and a description for every key of the server catalog', async () => {
    const keys = await serverKeys();
    expect(keys.length).toBeGreaterThanOrEqual(19);
    expect(keys.filter((key) => !SETTING_TEXTS[key]?.name || !SETTING_TEXTS[key]?.description)).toEqual([]);
    expect(Object.keys(SETTING_TEXTS).filter((key) => !keys.includes(key))).toEqual([]);
  });
});
