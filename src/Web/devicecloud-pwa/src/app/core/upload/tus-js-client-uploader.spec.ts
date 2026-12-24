import { HttpStack } from 'tus-js-client';
import { TusJsClientUploader } from './tus-js-client-uploader';
import { TransferFailure, TransferRequest } from './tus-uploader';

// The test runner resolves the Node build of the library; the application is built with the browser one.
// @ts-expect-error: that build ships without its own types.
vi.mock('tus-js-client', () => import('tus-js-client/lib.esm/browser/index.js'));

interface Seen {
  method: string;
  url: string;
  headers: Record<string, string>;
  size: number;
}
/** What the fake server answers instead of its normal behaviour; 'cut' is a lost connection. */
type Fault = 'cut' | { status: number; headers?: Record<string, string> };

/** A tus server behind the `HttpStack` of the real library. */
class FakeTus {
  readonly seen: Seen[] = [];
  offset = 0;
  length = 0;
  faults: ((request: Seen) => Fault | undefined)[] = [];

  once(method: string, fault: Fault): void {
    let used = false;
    this.faults.push((r) => (!used && r.method === method ? ((used = true), fault) : undefined));
  }

  methods(): string[] {
    return this.seen.map((r) => r.method);
  }

  readonly stack: HttpStack = {
    getName: () => 'fake',
    createRequest: (method: string, url: string) => {
      const headers: Record<string, string> = {};
      return {
        getMethod: () => method,
        getURL: () => url,
        setHeader: (k: string, v: string) => void (headers[k] = v),
        getHeader: (k: string) => headers[k],
        setProgressHandler: () => {},
        abort: async () => {},
        getUnderlyingObject: () => null,
        send: async (body?: Blob | null) => {
          const request = { method, url, headers: { ...headers }, size: body?.size ?? 0 };
          this.seen.push(request);
          const fault = this.faults.map((f) => f(request)).find((f) => f !== undefined);
          if (fault === 'cut') throw new Error('network');
          if (fault) return response(fault.status, fault.headers);
          if (method === 'POST') {
            this.length = Number(headers['Upload-Length']);
            this.offset = 0;
            return response(201, { Location: '/uploads/r1' });
          }
          if (method === 'PATCH') this.offset += request.size;
          return response(method === 'HEAD' ? 200 : 204, { 'Upload-Offset': String(this.offset), 'Upload-Length': String(this.length) });
        },
      };
    },
  } as unknown as HttpStack;
}

const response = (status: number, headers: Record<string, string> = {}) => ({
  getStatus: () => status,
  getHeader: (k: string) => headers[k],
  getBody: () => '',
  getUnderlyingObject: () => null,
});

describe('TusJsClientUploader (issue 0158)', () => {
  let server: FakeTus;
  let tokens: number;
  let refreshes: number;
  let failures: TransferFailure[];
  let done: number;
  let unreachable: number;

  beforeEach(() => {
    vi.useFakeTimers();
    localStorage.clear();
    server = new FakeTus();
    tokens = refreshes = done = unreachable = 0;
    failures = [];
  });

  afterEach(() => vi.useRealTimers());

  const create = (over: Partial<TransferRequest> = {}) =>
    new TusJsClientUploader(server.stack).create({
      uploadId: 'u1',
      file: new Blob(['x'.repeat(10)]),
      mtime: '2026-01-02T03:04:05.000Z',
      chunkSize: 4,
      accessToken: () => Promise.resolve(`t${++tokens}`),
      refresh: () => Promise.resolve(++refreshes > 0),
      signedIn: () => true,
      progress: () => {},
      done: () => done++,
      failed: (f) => failures.push(f),
      unreachable: () => unreachable++,
      ...over,
    });

  const run = (ms = 0) => vi.advanceTimersByTimeAsync(ms);
  const start = async (over: Partial<TransferRequest> = {}) => {
    const transfer = create(over);
    transfer.start();
    await run();
    return transfer;
  };

  it('sends the file in chunks, with a bearer asked per request and no file name, and stores nothing', async () => {
    await start();

    expect(server.methods()).toEqual(['POST', 'PATCH', 'PATCH', 'PATCH']);
    expect(server.seen.map((r) => r.size)).toEqual([0, 4, 4, 2]);
    expect(server.seen.map((r) => r.headers['Authorization'])).toEqual(['Bearer t1', 'Bearer t2', 'Bearer t3', 'Bearer t4']);
    // Past the service worker of the browser.
    expect(server.seen.map((r) => r.headers['ngsw-bypass'])).toEqual(['true', 'true', 'true', 'true']);
    const keys = server.seen[0].headers['Upload-Metadata'].split(',').map((p) => p.split(' ')[0]);
    expect(keys.sort()).toEqual(['mtime', 'size', 'uploadId']);
    expect(done).toBe(1);
    expect(localStorage.length).toBe(0);
  });

  it('after a cut it asks the offset with HEAD and sends only what is missing', async () => {
    let patches = 0;
    server.faults.push((r) => (r.method === 'PATCH' && ++patches === 2 ? 'cut' : undefined));

    await start();
    await run(1000);

    expect(server.methods()).toEqual(['POST', 'PATCH', 'PATCH', 'HEAD', 'PATCH', 'PATCH']);
    expect(server.seen.at(-2)!.headers['Upload-Offset']).toBe('4');
    expect(unreachable).toBe(1);
    expect(server.offset).toBe(10);
    expect(done).toBe(1);
  });

  it('resumes after an offset conflict', async () => {
    server.once('PATCH', { status: 409 });

    await start();
    await run(1000);

    expect(server.methods().slice(0, 4)).toEqual(['POST', 'PATCH', 'HEAD', 'PATCH']);
    expect(done).toBe(1);
  });

  it('recreates an expired resource with the same uploadId', async () => {
    server.once('PATCH', 'cut');
    server.once('HEAD', { status: 404 });

    await start();
    await run(10_000);

    expect(server.methods().slice(0, 4)).toEqual(['POST', 'PATCH', 'HEAD', 'POST']);
    expect(server.seen[3].headers['Upload-Metadata']).toBe(server.seen[0].headers['Upload-Metadata']);
    expect(done).toBe(1);
  });

  it('takes the live resource of 409 upload_in_progress', async () => {
    server.length = 10;
    server.once('POST', { status: 409, headers: { 'Upload-Error': 'upload_in_progress', Location: '/uploads/live' } });

    await start();
    await run(1000);

    expect(server.seen[1].method).toBe('HEAD');
    expect(server.seen[1].url).toContain('/uploads/live');
    expect(done).toBe(1);
  });

  it('keeps trying while the token cannot be had for the moment', async () => {
    let asked = 0;

    await start({ accessToken: () => Promise.resolve(++asked <= 3 ? null : 't') });
    await run(10_000);

    expect(failures).toEqual([]);
    expect(done).toBe(1);
  });

  it('keeps trying when the refresh after a 401 fails for the moment', async () => {
    server.once('PATCH', { status: 401 });

    await start({ refresh: () => Promise.resolve(++refreshes > 1) });
    await run(10_000);

    expect(failures).toEqual([]);
    expect(done).toBe(1);
  });

  it('gives up resumable when the token never comes back and the Session is still there', async () => {
    await start({ accessToken: () => Promise.resolve(null) });
    await run(600_000);

    expect(failures).toEqual([{ status: 401, code: null, resumable: true }]);
    expect(server.seen).toEqual([]);
  });

  it('ends at once without a token when the Session is over', async () => {
    await start({ accessToken: () => Promise.resolve(null), signedIn: () => false });

    expect(failures).toEqual([{ status: 401, code: null, resumable: false }]);
  });

  it('says so when the local file can no longer be read, without retrying', async () => {
    const file = new Blob(['x'.repeat(10)]);
    const slice = file.slice.bind(file);
    file.slice = (from?: number, to?: number) =>
      Object.assign(slice(from, to), { arrayBuffer: () => Promise.reject(new DOMException('', 'NotReadableError')) });
    server.faults.push((r) => (r.method === 'PATCH' ? 'cut' : undefined));

    await start({ file: file as File });
    await run(600_000);

    expect(failures).toEqual([{ status: 0, code: null, resumable: false, unreadable: true }]);
    expect(server.methods()).toEqual(['POST', 'PATCH']);
    expect(unreachable).toBe(0);
  });

  it('refreshes once on 401 and does not loop', async () => {
    server.faults.push((r) => (r.method === 'PATCH' ? { status: 401 } : undefined));

    await start();
    await run(600_000);

    expect(refreshes).toBe(1);
    expect(server.methods()).toEqual(['POST', 'PATCH', 'HEAD', 'PATCH']);
    expect(failures).toEqual([{ status: 401, code: null, resumable: false }]);
  });

  it.each([429, 503])('waits Retry-After on %d', async (status) => {
    server.once('PATCH', { status, headers: { 'Retry-After': '20', 'Upload-Error': 'storage_busy' } });

    await start();
    await run(19_000);
    expect(server.methods()).toEqual(['POST', 'PATCH']);
    await run(1000);

    expect(server.methods()[2]).toBe('HEAD');
    expect(done).toBe(1);
  });

  it.each([
    [410, 'upload_gone'],
    [460, 'hash_mismatch'],
    [507, 'quota_exceeded'],
    [409, 'name_conflict'],
    [403, 'denied'],
  ])('does not retry %d %s', async (status, code) => {
    server.once('PATCH', { status, headers: { 'Upload-Error': code } });

    await start();
    await run(600_000);

    expect(server.methods()).toEqual(['POST', 'PATCH']);
    expect(failures).toEqual([{ status, code, resumable: false }]);
  });

  it('does not recreate a resource that HEAD says is gone', async () => {
    server.once('PATCH', 'cut');
    server.once('HEAD', { status: 410, headers: { 'Upload-Error': 'upload_gone' } });

    await start();
    await run(600_000);

    expect(server.methods()).toEqual(['POST', 'PATCH', 'HEAD']);
    expect(failures).toEqual([{ status: 410, code: 'upload_gone', resumable: false }]);
  });

  it('gives up after ten retries without progress, and can be started again', async () => {
    server.faults.push((r) => (r.method !== 'POST' ? 'cut' : undefined));

    const transfer = await start();
    await run(600_000);

    expect(server.seen).toHaveLength(2 + 10);
    expect(failures).toEqual([{ status: 0, code: null, resumable: true }]);
    server.faults = [];
    transfer.start();
    await run();
    expect(done).toBe(1);
  });

  it('does not revive when stopped during a retry delay', async () => {
    server.once('PATCH', 'cut');
    const transfer = await start();

    transfer.stop();
    await run(600_000);

    expect(server.methods()).toEqual(['POST', 'PATCH']);
  });

  it('does not send anything when stopped while the token is being obtained', async () => {
    let release!: (token: string) => void;
    const transfer = await start({ accessToken: () => new Promise<string>((resolve) => (release = resolve)) });

    transfer.stop();
    release('late');
    await run(600_000);

    expect(server.seen).toEqual([]);
    expect(failures).toEqual([]);
  });

  it('does not send anything when stopped right after start', async () => {
    const transfer = create();

    transfer.start();
    transfer.stop();
    await run(600_000);

    expect(server.seen).toEqual([]);
  });

  it('counts a 503 blob_unavailable as received: finalizing again needs no bytes', async () => {
    server.faults.push((r) => (r.method === 'PATCH' && r.size === 2 ? { status: 503, headers: { 'Upload-Error': 'blob_unavailable' } } : undefined));

    await start();
    await run(600_000);

    expect(server.methods()).toEqual(['POST', 'PATCH', 'PATCH', 'PATCH']);
    expect(done).toBe(1);
  });

  describe('in the Android app (issue 0244)', () => {
    const SERVER = 'https://nas.local:8443';
    const launch = async (location?: string) => {
      if (location) server.once('POST', { status: 201, headers: { Location: location } });
      new TusJsClientUploader(server.stack, { baseUrl: SERVER, native: true })
        .create({
          uploadId: 'u1',
          file: new Blob(['x'.repeat(4)]),
          mtime: '2026-01-02T03:04:05.000Z',
          chunkSize: 4,
          accessToken: () => Promise.resolve('at'),
          refresh: () => Promise.resolve(true),
          signedIn: () => true,
          progress: () => {},
          done: () => done++,
          failed: (f) => failures.push(f),
          unreachable: () => unreachable++,
        })
        .start();
      await run();
    };

    it('uploads to the configured server', async () => {
      await launch();
      expect(server.seen.map((r) => [r.method, r.url, r.headers['Authorization']])).toEqual([
        ['POST', `${SERVER}/uploads`, 'Bearer at'],
        ['PATCH', `${SERVER}/uploads/r1`, 'Bearer at'],
      ]);
    });

    it('sends no ngsw-bypass, which the CORS of the server does not allow (identity.md section 14.2)', async () => {
      await launch();
      expect(server.seen.map((r) => r.headers['ngsw-bypass'])).toEqual([undefined, undefined]);
    });

    it.each(['https://evil.example/uploads/r1', 'https://nas.local:8443.evil.example/uploads/r1'])(
      'never sends the bearer to %s',
      async (location) => {
        await launch(location);
        const patch = server.seen.find((r) => r.method === 'PATCH');
        expect(patch?.headers['Authorization']).toBeUndefined();
        expect(server.seen[0].headers['Authorization']).toBe('Bearer at');
      },
    );
  });
});
