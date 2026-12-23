import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { file, folder } from './testing';
import { THUMBNAIL_CONCURRENCY, Thumbnails } from './thumbnails';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));
const webp = () => new Blob(['x'], { type: 'image/webp' });

describe('Thumbnails (issue 0154)', () => {
  let backend: HttpTestingController;
  let thumbnails: Thumbnails;
  let created: number;
  let revoked: string[];
  const original = { create: URL.createObjectURL, revoke: URL.revokeObjectURL };

  beforeEach(() => {
    created = 0;
    revoked = [];
    URL.createObjectURL = () => `blob:${++created}`;
    URL.revokeObjectURL = (url: string) => void revoked.push(url);
    TestBed.configureTestingModule({ providers: [Thumbnails, provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
    thumbnails = TestBed.inject(Thumbnails);
  });

  afterEach(() => {
    backend.verify();
    URL.createObjectURL = original.create;
    URL.revokeObjectURL = original.revoke;
  });

  const requests = () => backend.match((r) => r.url.endsWith('/thumbnail'));
  const files = (count: number) => Array.from({ length: count }, (_, i) => file(`f${i}`));

  it('asks only for files, a few at a time, with size s and the Versión', async () => {
    thumbnails.want([folder('d'), ...files(THUMBNAIL_CONCURRENCY + 2)]);
    const first = requests();
    expect(first).toHaveLength(THUMBNAIL_CONCURRENCY);
    expect(first[0].request.url).toBe('/api/nodes/f0/thumbnail');
    expect(first[0].request.params.get('size')).toBe('s');
    expect(first[0].request.params.get('versionId')).toBe('v-f0');

    first[0].flush(webp());
    await tick();
    const next = requests();
    expect(next.map((r) => r.request.url)).toEqual([`/api/nodes/f${THUMBNAIL_CONCURRENCY}/thumbnail`]);
    [...first.slice(1), ...next].forEach((r) => r.flush(webp()));
    await tick();
    requests().forEach((r) => r.flush(webp()));
    await tick();
    expect(thumbnails.urls().get('v-f0')).toBe('blob:1');
  });

  it('does not ask for rows that left the screen before their turn', async () => {
    thumbnails.want(files(THUMBNAIL_CONCURRENCY + 1));
    const first = requests();
    thumbnails.want([file('other')]);
    first.forEach((r) => r.flush(webp()));
    await tick();
    const next = requests();
    expect(next.map((r) => r.request.url)).toEqual(['/api/nodes/other/thumbnail']);
    next[0].flush(webp());
  });

  it('keeps the generic icon for a missing thumbnail or one that is not WebP, without asking again', async () => {
    thumbnails.want([file('a'), file('b')]);
    const [a, b] = requests();
    a.flush(new Blob(), { status: 404, statusText: 'Not Found' });
    b.flush(new Blob(['<svg/>'], { type: 'image/svg+xml' }));
    await tick();
    thumbnails.want([file('a'), file('b')]);

    expect(requests()).toHaveLength(0);
    expect(thumbnails.urls().size).toBe(0);
    expect(created).toBe(0);
  });

  it('revokes every object URL when the folder is left, and ignores late answers', async () => {
    thumbnails.want([file('a'), file('b')]);
    const [a, b] = requests();
    a.flush(webp());
    await tick();

    thumbnails.clear();
    b.flush(webp());
    await tick();

    expect(revoked).toEqual(['blob:1']);
    expect(created).toBe(1);
    expect(thumbnails.urls().size).toBe(0);
  });

  it('revokes them when its page is destroyed', async () => {
    thumbnails.want([file('a')]);
    requests()[0].flush(webp());
    await tick();
    TestBed.resetTestingModule();
    expect(revoked).toEqual(['blob:1']);
  });
});
