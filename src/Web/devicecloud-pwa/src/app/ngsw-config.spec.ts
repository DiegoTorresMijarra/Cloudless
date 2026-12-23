/** pwa.md section 10.1: the service worker caches the application shell only. */
describe('ngsw-config.json', () => {
  async function config() {
    const name = 'node:fs';
    const fs = await import(/* @vite-ignore */ name);
    return JSON.parse(fs.readFileSync('ngsw-config.json', 'utf8') as string);
  }

  it('has no data groups and only build resources in its asset groups', async () => {
    const { dataGroups, assetGroups } = await config();
    expect(dataGroups).toBeUndefined();
    const patterns: string[] = assetGroups.flatMap((g: { resources: { files?: string[]; urls?: string[] } }) => [
      ...(g.resources.files ?? []),
      ...(g.resources.urls ?? []),
    ]);
    const build = /^\/(favicon\.ico|index(\.csr)?\.html|manifest\.webmanifest|\*\.(css|js)|(assets|media|icons)\/\*\*)$/;
    expect(patterns.filter((p) => !build.test(p))).toEqual([]);
  });

  it('leaves server paths out of the navigation fallback', async () => {
    const { navigationUrls } = await config();
    expect(navigationUrls).toEqual(expect.arrayContaining(['!/api/**', '!/connect/**', '!/uploads/**', '!/.well-known/**']));
  });
});
