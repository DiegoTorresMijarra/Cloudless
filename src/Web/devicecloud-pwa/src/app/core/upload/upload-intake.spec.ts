import { LiveAnnouncer } from '@angular/cdk/a11y';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Subject } from 'rxjs';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { AuthService } from '../auth/auth.service';
import { ConflictData } from './conflict-dialog';
import { Decision } from './conflicts';
import { Selection } from './dropped-items';
import { UploadIntake } from './upload-intake';
import { UploadItem, UploadQueue, UploadRequest } from './upload-queue';

const tick = async (ms = 0) => void (await vi.advanceTimersByTimeAsync(ms));
const selection = (paths: string[], emptyFolders: string[] = []): Selection => ({
  files: paths.map((path) => ({ path, file: new File(['x'], path.split('/').pop()!) })),
  emptyFolders,
  unreadable: [],
});

describe('UploadIntake (issue 0159)', () => {
  let backend: HttpTestingController;
  let intake: UploadIntake;
  let added: string[];
  let skipped: number;
  let failed: unknown[][];
  let dropped: string[];
  let retried: unknown[][];
  let asked: ConflictData[];
  let answer: (data: ConflictData) => void;
  let items: UploadItem[];
  const completed = new Subject<string>();
  const refreshed: string[] = [];
  const cancellations = new Subject<void>();
  completed.subscribe((id) => refreshed.push(id));

  /** Decides every conflict of a dialog with the first option that admits it. */
  const decide =
    (...decisions: Decision[]) =>
    (data: ConflictData) =>
      decisions.forEach((d, i) => data.decisions.set(i, d));

  beforeEach(() => {
    vi.useFakeTimers();
    [added, failed, dropped, retried, asked, items] = [[], [], [], [], [], []];
    skipped = 0;
    refreshed.length = 0;
    answer = () => {};
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: () => ({ id: 'me' }) } },
        { provide: LiveAnnouncer, useValue: { announce: () => Promise.resolve() } },
        {
          provide: AppDialogs,
          useValue: {
            open: async (_c: unknown, options: { data: ConflictData }) => {
              asked.push(options.data);
              answer(options.data);
            },
          },
        },
        {
          provide: UploadQueue,
          useValue: {
            completed,
            cancellations,
            items: () => items,
            add: (_id: string, files: UploadRequest[]) => added.push(...files.map((f) => `${f.path} ${f.namePolicy}`)),
            skip: (n: number) => (skipped += n),
            fail: (...args: unknown[]) => failed.push(args),
            drop: (key: string) => dropped.push(key),
            retry: (...args: unknown[]) => retried.push(args),
          },
        },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    intake = TestBed.inject(UploadIntake);
  });

  afterEach(() => {
    vi.useRealTimers();
    backend.verify();
  });

  /** Answers the next path-lookup with `statuses` by path, `missing` for the others. */
  async function lookup(statuses: Record<string, string> = {}, node = 'd') {
    await tick();
    const request = backend.expectOne(`/api/nodes/${node}/path-lookup`);
    const paths: string[] = request.request.body.paths;
    request.flush({ results: paths.map((path) => ({ path, status: statuses[path] ?? 'missing' })) });
    await tick();
    return paths;
  }

  it('queues what is not there with FailIfExists, without asking', async () => {
    void intake.add('d', selection(['Viaje/dia1/a.jpg', 'b.txt']));

    expect(await lookup()).toEqual(['Viaje/dia1/a.jpg', 'b.txt']);
    expect(added).toEqual(['Viaje/dia1/a.jpg FailIfExists', 'b.txt FailIfExists']);
    expect(asked).toEqual([]);
  });

  it('asks once for the conflicts of a batch and registers what was decided', async () => {
    answer = decide('addVersion', 'keepBoth', 'skip');
    void intake.add('d', selection(['a', 'b', 'c', 'n']));

    await lookup({ a: 'file', b: 'folder', c: 'file' });

    expect(asked.map((d) => d.conflicts)).toEqual([[{ path: 'a', status: 'file' }, { path: 'b', status: 'folder' }, { path: 'c', status: 'file' }]]);
    expect(added).toEqual(['a AddVersion', 'b CreateWithSuffix', 'n FailIfExists']);
    expect(skipped).toBe(1);
  });

  it('looks up in batches of 1000 and keeps "apply to all" between them', async () => {
    const paths = Array.from({ length: 1001 }, (_, i) => `f${i}`);
    answer = (data) => {
      data.choice.all = 'keepBoth';
      decide('keepBoth')(data);
    };
    void intake.add('d', selection(paths));

    expect(await lookup({ f0: 'file' })).toHaveLength(1000);
    expect(await lookup({ f1000: 'file' })).toEqual(['f1000']);

    expect(asked).toHaveLength(1);
    expect(added).toContain('f1000 CreateWithSuffix');
    expect(added).toHaveLength(1001);
  });

  it('asks again when "apply to all" is not admitted', async () => {
    answer = (data) => {
      data.choice.all = 'addVersion';
      decide('addVersion')(data);
    };
    const paths = Array.from({ length: 1001 }, (_, i) => `f${i}`);
    void intake.add('d', selection(paths));
    await lookup({ f0: 'file' });
    await lookup({ f1000: 'folder' });

    expect(asked).toHaveLength(2);
  });

  it('uploads nothing of what was left undecided, asks no more and counts it', async () => {
    const paths = Array.from({ length: 1002 }, (_, i) => `f${i}`);
    void intake.add('d', selection(paths));

    await lookup({ f0: 'file' });
    await lookup({ f1000: 'file' });

    expect(asked).toHaveLength(1);
    expect(added).toHaveLength(1000);
    expect(added.some((a) => a.startsWith('f0 ') || a.startsWith('f1000 '))).toBe(false);
    expect(skipped).toBe(2);
  });

  it('queues with FailIfExists when the lookup fails, and waits out a rate limit', async () => {
    void intake.add('d', selection(['a']));
    await tick();
    backend.expectOne('/api/nodes/d/path-lookup').flush({ code: 'rate_limited' }, { status: 429, statusText: 'x', headers: { 'Retry-After': '30' } });
    await tick(29_000);
    backend.expectNone('/api/nodes/d/path-lookup');
    await tick(1000);
    backend.expectOne('/api/nodes/d/path-lookup').flush({}, { status: 500, statusText: 'x' });
    await tick();

    expect(added).toEqual(['a FailIfExists']);
  });

  it('creates the empty folders level by level, reusing the ones that exist', async () => {
    void intake.add('d', selection([], ['V/x/pendiente', 'V/y']));
    await tick();
    const create = async (parent: string, name: string, id: string) => {
      const request = backend.expectOne(`/api/nodes/${parent}/folders`);
      expect(request.request.body).toEqual({ name });
      request.flush({ id });
      await tick();
    };

    backend.expectOne('/api/nodes/d/folders').flush({ code: 'name_conflict' }, { status: 409, statusText: 'x' });
    await tick();
    backend.expectOne('/api/nodes/d/path-lookup').flush({ results: [{ path: 'V', status: 'folder', nodeId: 'v' }] });
    await tick();
    await create('v', 'x', 'vx');
    await create('v', 'y', 'vy');
    await create('vx', 'pendiente', 'p');

    expect(failed).toEqual([]);
    expect(refreshed).toEqual(['d']);
  });

  it('shows an error when a folder name belongs to a file', async () => {
    void intake.add('d', selection([], ['notas/vacia']));
    await tick();
    backend.expectOne('/api/nodes/d/folders').flush({ code: 'name_conflict' }, { status: 409, statusText: 'x' });
    await tick();
    backend.expectOne('/api/nodes/d/path-lookup').flush({ results: [{ path: 'notas', status: 'file', nodeId: 'n' }] });
    await tick();

    expect(failed).toEqual([['d', 'notas/vacia', 'name_conflict', 409]]);
  });

  describe('«Cancelar todo»', () => {
    it('queues nothing of what was still being looked up, nor of the selections waiting', async () => {
      void intake.add('d', selection(['a']));
      void intake.add('d', selection(['b']));
      await tick();
      const request = backend.expectOne('/api/nodes/d/path-lookup');

      cancellations.next();
      request.flush({ results: [{ path: 'a', status: 'missing' }] });
      await tick();

      expect(added).toEqual([]);
      expect(backend.match('/api/nodes/d/path-lookup')).toHaveLength(0);
    });

    it('creates no more empty folders, and refreshes for the ones already made', async () => {
      void intake.add('d', selection([], ['uno/dos']));
      await tick();
      const first = backend.expectOne((r) => r.method === 'POST');

      cancellations.next();
      first.flush({ id: 'uno-id' });
      await tick();

      expect(backend.match((r) => r.method === 'POST')).toHaveLength(0);
      expect(refreshed).toEqual(['d']);
    });

    it('takes what is chosen afterwards', async () => {
      cancellations.next();
      void intake.add('d', selection(['c']));
      await lookup();

      expect(added).toEqual(['c FailIfExists']);
    });
  });

  describe('a name taken in the meantime', () => {
    beforeEach(() => (items = [{ key: 'k', parentId: 'd', name: 'x/a', state: 'conflict' } as UploadItem]));

    it.each([
      ['addVersion', [['k', 'AddVersion']], []],
      ['keepBoth', [['k', 'CreateWithSuffix']], []],
      ['skip', [], ['k']],
    ] as const)('asks again and does %s', async (decision, expectedRetry, expectedDrop) => {
      answer = decide(decision);
      void intake.resolve('k');
      await lookup({ 'x/a': 'file' });

      expect(retried).toEqual(expectedRetry);
      expect(dropped).toEqual(expectedDrop);
    });

    it('registers again without asking when the name is free', async () => {
      void intake.resolve('k');
      await lookup();

      expect(asked).toEqual([]);
      expect(retried).toEqual([['k', 'FailIfExists']]);
    });

    it('leaves it as it was when the dialog is closed', async () => {
      void intake.resolve('k');
      await lookup({ 'x/a': 'file' });

      expect([retried, dropped]).toEqual([[], []]);
    });
  });

  it('warns before leaving while the selection is being analysed', async () => {
    const leave = () => {
      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);
      return event.defaultPrevented;
    };
    let whileAsking: boolean | undefined;
    answer = (data) => {
      whileAsking = leave();
      decide('keepBoth')(data);
    };

    const run = intake.add('d', selection(['a']));
    await tick();
    expect(leave()).toBe(true);
    await lookup({ a: 'file' });
    await run;

    expect(whileAsking).toBe(true);
    expect(leave()).toBe(false);
  });
});
