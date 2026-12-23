import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { FolderStore } from './folder-store';
import { detail, file } from './testing';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('FolderStore (issue 0154)', () => {
  let backend: HttpTestingController;
  let store: FolderStore;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [FolderStore, provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
    store = TestBed.inject(FolderStore);
  });

  afterEach(() => backend.verify());

  const node = (id: string) => backend.expectOne(`/api/nodes/${id}`);
  const children = (id: string, cursor: string | null = null) =>
    backend.expectOne((r) => r.url === `/api/nodes/${id}/children` && r.params.get('cursor') === cursor);
  const permissions = (id: string) => backend.expectOne(`/api/nodes/${id}/permissions/mine`);

  async function open(id: string, items = [file('a')], nextCursor: string | null = null) {
    void store.open(id);
    node(id).flush(detail(id, [{ id, name: id }]));
    await tick();
    permissions(id).flush({ actions: ['read', 'write'] });
    children(id).flush({ items, nextCursor });
    await tick();
  }

  it('loads the node, its first page and the actions of the folder', async () => {
    await open('n1');
    expect(store.node()?.id).toBe('n1');
    expect(store.items().map((i) => i.id)).toEqual(['a']);
    expect([...store.actions()]).toEqual(['read', 'write']);
    expect(store.complete()).toBe(true);
    expect(store.loading()).toBe(false);
  });

  it('follows the cursor even after a page that came empty, one request at a time', async () => {
    await open('n1', [], 'c1');
    expect(store.complete()).toBe(false);

    void store.loadMore();
    void store.loadMore();
    children('n1', 'c1').flush({ items: [file('a')], nextCursor: 'c2' });
    await tick();
    void store.loadMore();
    children('n1', 'c2').flush({ items: [file('b')], nextCursor: null });
    await tick();

    expect(store.items().map((i) => i.id)).toEqual(['a', 'b']);
    expect(store.complete()).toBe(true);
    void store.loadMore();
    backend.expectNone(() => true);
  });

  it('drops the answers of the folder left behind', async () => {
    await open('n1', [file('a')], 'c1');
    void store.loadMore();
    const late = children('n1', 'c1');

    await open('n2', [file('z')]);
    late.flush({ items: [file('b')], nextCursor: null });
    await tick();

    expect(store.node()?.id).toBe('n2');
    expect(store.items().map((i) => i.id)).toEqual(['z']);
  });

  it('starts again from the beginning when the cursor is no longer valid', async () => {
    await open('n1', [file('a')], 'old');
    void store.loadMore();
    children('n1', 'old').flush({ code: 'invalid_cursor' }, { status: 400, statusText: 'Bad Request' });
    await tick();
    children('n1').flush({ items: [file('b')], nextCursor: null });
    await tick();

    expect(store.items().map((i) => i.id)).toEqual(['b']);
  });

  it('keeps the rows on screen while it starts again (0161)', async () => {
    await open('n1', [file('a')], 'old');
    void store.loadMore();
    children('n1', 'old').flush({ code: 'invalid_cursor' }, { status: 400, statusText: 'Bad Request' });
    await tick();
    const onScreen = store.items().map((i) => i.id);
    children('n1').flush({ items: [file('a')], nextCursor: null });
    expect(onScreen).toEqual(['a']);
  });

  it('keeps what it had after a failed page, and tries it again when asked', async () => {
    await open('n1', [file('a')], 'c1');
    void store.loadMore();
    children('n1', 'c1').flush(null, { status: 500, statusText: 'Error' });
    await tick();
    expect(store.failed()).toBe(true);
    expect(store.items()).toHaveLength(1);

    void store.loadMore();
    children('n1', 'c1').flush({ items: [file('b')], nextCursor: null });
    await tick();
    expect(store.failed()).toBe(false);
    expect(store.items()).toHaveLength(2);
  });

  it('marks a node that is gone or hidden as missing', async () => {
    void store.open('gone');
    node('gone').flush({ code: 'node_not_found' }, { status: 404, statusText: 'Not Found' });
    await tick();
    expect(store.missing()).toBe(true);
    expect(store.loading()).toBe(false);
  });

  it('asks for no children of a file', async () => {
    void store.open('f');
    node('f').flush({ ...detail('f', [{ id: 'f', name: 'a.txt' }]), kind: 'file' });
    await tick();
    permissions('f').flush({ actions: ['read'] });
    await tick();
    expect(store.node()?.kind).toBe('file');
    expect(store.complete()).toBe(true);
  });

  it('groups the refreshes of many uploads and still shows the last one (issue 0159)', async () => {
    await open('n1');
    vi.useFakeTimers();
    try {
      for (let i = 0; i < 50; i++) void store.refreshSoon();
      const first = backend.match((r) => r.url === '/api/nodes/n1/children');
      expect(first).toHaveLength(1);
      first[0].flush({ items: [file('a')], nextCursor: null });
      await vi.advanceTimersByTimeAsync(1999);
      backend.expectNone((r) => r.url === '/api/nodes/n1/children');
      await vi.advanceTimersByTimeAsync(1);
      children('n1').flush({ items: [file('a'), file('b')], nextCursor: null });
      await vi.advanceTimersByTimeAsync(60_000);

      backend.expectNone((r) => r.url === '/api/nodes/n1/children');
      expect(store.items().map((i) => i.id)).toEqual(['a', 'b']);
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the actions that arrive after a reload of the folder', async () => {
    void store.open('n1');
    node('n1').flush(detail('n1', [{ id: 'n1', name: 'n1' }]));
    await tick();
    const late = permissions('n1');
    children('n1').flush({ items: [file('a')], nextCursor: null });
    await tick();
    void store.refresh();
    children('n1').flush({ items: [file('a')], nextCursor: null });
    late.flush({ actions: ['read', 'write'] });
    await tick();
    expect([...store.actions()]).toEqual(['read', 'write']);
  });

  it('retries the reload that failed', async () => {
    await open('n1', [file('a'), file('b')]);
    void store.refresh();
    children('n1').flush(null, { status: 500, statusText: 'x' });
    await tick();
    expect(store.failed()).toBe(true);

    void store.retry();
    children('n1').flush({ items: [file('a')], nextCursor: null });
    await tick();
    expect([store.failed(), store.items().map((i) => i.id)]).toEqual([false, ['a']]);
  });

  it('retries the next page that failed', async () => {
    await open('n1', [file('a')], 'c1');
    void store.loadMore();
    children('n1', 'c1').flush(null, { status: 500, statusText: 'x' });
    await tick();
    void store.retry();
    children('n1', 'c1').flush({ items: [file('b')], nextCursor: null });
    await tick();
    expect(store.items().map((i) => i.id)).toEqual(['a', 'b']);
  });
});
