import { LiveAnnouncer } from '@angular/cdk/a11y';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { UploadLimits } from '../../shared/api/upload-api';
import { AuthService } from '../auth/auth.service';
import { ConnectivityService } from '../connectivity/connectivity.service';
import { TUS_UPLOADER, TransferRequest } from './tus-uploader';
import { UploadQueue } from './upload-queue';

interface FakeTransfer {
  request: TransferRequest;
  running: boolean;
  starts: number;
}

describe('UploadQueue (issue 0158)', () => {
  let queue: UploadQueue;
  let backend: HttpTestingController;
  let transfers: FakeTransfer[];
  let announced: string[];
  let completed: string[];
  const user = signal<{ id: string } | null>({ id: 'me' });
  const online = signal(true);
  const limits: UploadLimits = { maxFileBytes: 100, maxPatchBytes: 50, maxConcurrentPatches: 8, maxBatchItems: 200 };

  beforeEach(() => {
    vi.useFakeTimers();
    user.set({ id: 'me' });
    online.set(true);
    transfers = [];
    announced = [];
    completed = [];
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user, getValidAccessToken: async () => 'token', refresh: async () => true } },
        { provide: ConnectivityService, useValue: { online, reportNoResponse: () => online.set(false), reportResponse: () => {} } },
        { provide: LiveAnnouncer, useValue: { announce: async (text: string) => void announced.push(text) } },
        {
          provide: TUS_UPLOADER,
          useValue: async () => ({
            create: (request: TransferRequest) => {
              const transfer: FakeTransfer = { request, running: false, starts: 0 };
              transfers.push(transfer);
              return {
                start: () => {
                  transfer.running = true;
                  transfer.starts++;
                },
                stop: () => (transfer.running = false),
              };
            },
          }),
        },
      ],
    });
    queue = TestBed.inject(UploadQueue);
    backend = TestBed.inject(HttpTestingController);
    queue.completed.subscribe((parent) => completed.push(parent));
  });

  afterEach(() => vi.useRealTimers());

  const tick = async (ms = 0) => {
    await vi.advanceTimersByTimeAsync(ms);
    TestBed.tick();
    await vi.advanceTimersByTimeAsync(0);
  };
  const files = (...names: string[]) => names.map((n) => new File(['0123456789'], n, { lastModified: 0 }));
  const states = () => queue.items().map((i) => i.state);
  const running = () => transfers.filter((t) => t.running).map((t) => t.request.uploadId);

  const sendLimits = async (over: Partial<UploadLimits> = {}) => {
    await tick();
    backend.expectOne('/api/uploads/limits').flush({ ...limits, ...over });
    await tick();
  };
  /** Answers the registration with an uploadId `u-<name>` per item. */
  const register = async () => {
    const request = backend.expectOne('/api/uploads/interactive');
    const items = request.request.body.items as { clientKey: string; relativePath: string }[];
    request.flush({ batchId: `b-${items[0].relativePath}`, items: items.map((i) => ({ clientKey: i.clientKey, uploadId: `u-${i.relativePath}` })) });
    await tick();
    return request.request.body;
  };
  const added = async (...names: string[]) => {
    queue.add('p1', files(...names));
    await sendLimits();
    return register();
  };
  /** The transfer of the upload ends and the server reports the Version. */
  const finish = async (name: string, over: object = {}) => {
    transfers.find((t) => t.request.uploadId === `u-${name}`)!.request.done();
    await tick();
    backend.expectOne(`/api/uploads/u-${name}`).flush({ uploadId: `u-${name}`, state: 'committed', result: 'created', finalName: name, ...over });
    await tick();
  };

  it('registers with FailIfExists and sends at most three files at once', async () => {
    const body = await added('a', 'b', 'c', 'd');

    expect(body.parentNodeId).toBe('p1');
    expect(body.items[0]).toEqual({ clientKey: expect.any(String), relativePath: 'a', size: 10, mtime: '1970-01-01T00:00:00.000Z', namePolicy: 'FailIfExists' });
    expect(running()).toEqual(['u-a', 'u-b', 'u-c']);
    expect(transfers[0].request.chunkSize).toBe(50);
    await finish('a');
    expect(running()).toContain('u-d');
    expect(completed).toEqual(['p1']);
  });

  it('never runs more files than the server takes PATCHes', async () => {
    queue.add('p1', files('a', 'b'));
    await sendLimits({ maxConcurrentPatches: 1 });
    await register();

    expect(running()).toEqual(['u-a']);
  });

  it('announces the start and the end, not the progress', async () => {
    await added('a', 'b');
    transfers[0].request.progress(5);
    await finish('a');
    await finish('b');

    expect(announced).toEqual(['Subiendo 2 ficheros', '2 ficheros subidos']);
    expect(queue.summary()).toMatchObject({ total: 2, done: 2, failed: 0, totalBytes: 20, sentBytes: 20 });
  });

  it('rejects bad names and files over the limit before registering', async () => {
    queue.add('p1', [...files('..', 'a\u0001', 'x'.repeat(256), 'ok'), new File(['x'.repeat(101)], 'big')]);
    await sendLimits();

    const body = await register();

    expect(body.items.map((i: { relativePath: string }) => i.relativePath)).toEqual(['ok']);
    expect(states()).toEqual(['failed', 'failed', 'failed', 'uploading', 'failed']);
    expect(queue.items()[4].message).toContain('demasiado grande');
    expect(queue.items().filter((i) => i.canRetry)).toEqual([]);
  });

  it('keeps the other batches going when one fails', async () => {
    queue.add('p1', files('a', 'b'));
    await sendLimits({ maxBatchItems: 1 });
    backend.expectOne('/api/uploads/interactive').flush({ code: 'quota_exceeded', scopes: [{ scope: 'space', missingBytes: 5 * 1024 * 1024 }] }, { status: 507, statusText: 'x' });
    await tick();
    await register();

    expect(states()).toEqual(['failed', 'uploading']);
    expect(queue.items()[0].message).toBe('No hay espacio: faltan 5 MB en el Espacio');
    expect(queue.items()[0].canRetry).toBe(true);
  });

  it('says there is no permission on 403', async () => {
    queue.add('p1', files('a'));
    await sendLimits();
    backend.expectOne('/api/uploads/interactive').flush({ code: 'node_action_denied' }, { status: 403, statusText: 'x' });
    await tick();

    expect(queue.items()[0].message).toBe('No tienes permiso para subir aquí');
    expect(queue.items()[0].canRetry).toBe(false);
  });

  it('waits Retry-After before registering again', async () => {
    queue.add('p1', files('a'));
    await sendLimits();
    backend.expectOne('/api/uploads/interactive').flush({ code: 'too_many_registered_uploads' }, { status: 429, statusText: 'x', headers: { 'Retry-After': '30' } });
    await tick(29_000);
    backend.expectNone('/api/uploads/interactive');
    await tick(1000);
    await register();

    expect(states()).toEqual(['uploading']);
  });

  it('pauses, resumes and cancels', async () => {
    await added('a', 'b');
    const [a, b] = queue.items().map((i) => i.key);

    queue.pause(a);
    await tick();
    expect(states()).toEqual(['paused', 'uploading']);
    expect(running()).toEqual(['u-b']);

    queue.resume(a);
    await tick();
    expect(running()).toEqual(['u-a', 'u-b']);
    expect(transfers[0].starts).toBe(2);

    queue.cancel(b);
    await tick();
    backend.expectOne('/api/uploads/u-b/cancel').flush(null);
    expect(queue.items().map((i) => i.name)).toEqual(['a']);
    expect(running()).toEqual(['u-a']);
    expect(queue.summary().cancelled).toBe(1);
  });

  it('cancelling or pausing while registering does not start it afterwards', async () => {
    queue.add('p1', files('a', 'b'));
    await sendLimits();
    const [a, b] = queue.items().map((i) => i.key);
    queue.cancel(a);
    queue.pause(b);
    await register();

    backend.expectOne('/api/uploads/u-a/cancel').flush(null);
    expect(running()).toEqual([]);
    expect(states()).toEqual(['paused']);
  });

  it('cancelling while waiting to register again sends nothing more', async () => {
    queue.add('p1', files('a'));
    await sendLimits();
    backend.expectOne('/api/uploads/interactive').flush({}, { status: 503, statusText: 'x', headers: { 'Retry-After': '5' } });
    await tick();
    queue.cancelAll();
    await tick(60_000);

    backend.expectNone('/api/uploads/interactive');
    expect(queue.items()).toEqual([]);
  });

  it('cancels whole batches', async () => {
    await added('a', 'b');
    queue.cancelAll();
    await tick();

    backend.expectOne('/api/uploads/interactive/b-a').flush(null);
    expect(queue.items()).toEqual([]);
    expect(running()).toEqual([]);
  });

  it('stops without connection and goes on when it is back', async () => {
    await added('a');

    online.set(false);
    await tick();
    expect(states()).toEqual(['offline']);
    expect(running()).toEqual([]);

    online.set(true);
    await tick();
    expect(running()).toEqual(['u-a']);
    expect(transfers).toHaveLength(1);
  });

  it('finalizes again when the finalization failed for the moment', async () => {
    await added('a');
    await finish('a', { state: 'pendingRetry', result: undefined, error: { code: 'blob_unavailable', retryable: true } });
    backend.expectOne('/api/uploads/u-a/finalize').flush({ result: 'created' });
    await tick();
    backend.match('/api/uploads/u-a').forEach((r) => r.flush({ uploadId: 'u-a', state: 'committed', result: 'created', finalName: 'a' }));
    await tick();

    expect(states()).toEqual(['done']);
  });

  it('keeps a name taken in the meantime as a conflict, registered again with the policy decided', async () => {
    await added('a');
    transfers[0].request.failed({ status: 409, code: 'name_conflict', resumable: false });
    await tick();

    expect(states()).toEqual(['conflict']);
    expect(queue.items()[0].canRetry).toBe(true);
    queue.retry(queue.items()[0].key, 'CreateWithSuffix');
    await tick();
    // The upload that could not be finished still holds quota.
    backend.expectOne('/api/uploads/u-a/cancel').flush(null);
    const request = backend.expectOne('/api/uploads/interactive');
    expect(request.request.body.items[0].namePolicy).toBe('CreateWithSuffix');
    request.flush({ batchId: 'b2', items: [{ clientKey: queue.items()[0].key, uploadId: 'u-a2' }] });
    await tick();
    expect(queue.items()).toHaveLength(1);
    expect(states()).toEqual(['uploading']);
  });

  it('registers each file with its path and policy, and shows the final name only when it changed', async () => {
    queue.add('p1', [
      { file: files('a')[0], path: 'Viaje/dia1/a', namePolicy: 'CreateWithSuffix' },
      { file: files('b')[0], path: 'Viaje/b', namePolicy: 'AddVersion' },
    ]);
    await sendLimits();
    const request = backend.expectOne('/api/uploads/interactive');
    expect(request.request.body.items.map((i: { relativePath: string; namePolicy: string }) => [i.relativePath, i.namePolicy])).toEqual([
      ['Viaje/dia1/a', 'CreateWithSuffix'],
      ['Viaje/b', 'AddVersion'],
    ]);
    expect(queue.items().map((i) => [i.name, i.state])).toEqual([['Viaje/dia1/a', 'pending'], ['Viaje/b', 'pending']]);
  });

  it('refuses a path with a segment that is not a name', async () => {
    queue.add('p1', [{ file: files('a')[0], path: 'x/../a', namePolicy: 'FailIfExists' }, { file: files('b')[0], path: '/b', namePolicy: 'FailIfExists' }]);
    await sendLimits();

    expect(states()).toEqual(['failed', 'failed']);
    backend.expectNone('/api/uploads/interactive');
  });

  it('counts the skipped ones, shows a failed path and drops a conflict the user omits', async () => {
    queue.skip(2);
    queue.fail('p1', 'notas/vacia', 'name_conflict', 409);
    expect(queue.summary().skipped).toBe(2);
    expect(queue.items().map((i) => [i.name, i.state, i.canRetry])).toEqual([['notas/vacia', 'failed', false]]);
    queue.clearFinished();
    expect([queue.summary().skipped, queue.items().length]).toEqual([0, 0]);

    await added('a');
    transfers[0].request.failed({ status: 409, code: 'name_conflict', resumable: false });
    await tick();
    queue.drop(queue.items()[0].key);
    backend.expectOne('/api/uploads/u-a/cancel').flush(null);
    expect([queue.items().length, queue.summary().skipped, queue.summary().cancelled]).toEqual([0, 1, 0]);
  });

  it('offers no retry for upload_gone and continues the same upload after exhausted retries', async () => {
    await added('a', 'b');
    transfers[0].request.failed({ status: 410, code: 'upload_gone', resumable: false });
    transfers[1].request.failed({ status: 0, code: null, resumable: true });
    await tick();

    expect(queue.items().map((i) => i.canRetry)).toEqual([false, true]);
    queue.retry(queue.items()[1].key);
    await tick();
    expect(transfers[1].starts).toBe(2);
    backend.expectNone('/api/uploads/interactive');
  });

  it('warns before leaving only while something is being uploaded', async () => {
    const leave = () => {
      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);
      return event.defaultPrevented;
    };
    await tick();
    expect(leave()).toBe(false);
    await added('a');
    expect(leave()).toBe(true);
    await finish('a');
    expect(leave()).toBe(false);
  });

  it('stops and forgets everything when the user signs out', async () => {
    await added('a');

    user.set(null);
    await tick();

    expect(queue.items()).toEqual([]);
    expect(running()).toEqual([]);
  });

  describe('a cut while registering or saving', () => {
    const waiting = 'Esperando a la conexión';
    const cut = (url: string) => backend.expectOne(url).error(new ProgressEvent('error'));
    const reconnect = async () => {
      online.set(true);
      await tick();
    };
    const rows = () => queue.items().map((i) => [i.state, i.message, i.canRetry]);

    it('waits when the limits cannot be asked, and registers once when the connection is back', async () => {
      queue.add('p1', files('a', 'b'));
      await tick();
      cut('/api/uploads/limits');
      await tick(60_000);

      expect(rows()).toEqual([['offline', waiting, false], ['offline', waiting, false]]);
      backend.expectNone('/api/uploads/limits');

      await reconnect();
      await sendLimits();
      expect((await register()).items).toHaveLength(2);
      expect(running()).toEqual(['u-a', 'u-b']);
    });

    it.each([
      ['no response', (url: string) => cut(url)],
      ['the empty 504 of the service worker', (url: string) => backend.expectOne(url).flush(null, { status: 504, statusText: 'x' })],
    ])('waits when the registration gets %s, and registers once when the connection is back', async (_, lose) => {
      queue.add('p1', files('a', 'b'));
      await sendLimits();
      lose('/api/uploads/interactive');
      await tick(60_000);

      expect(rows()).toEqual([['offline', waiting, false], ['offline', waiting, false]]);
      backend.expectNone('/api/uploads/interactive');

      await reconnect();
      expect((await register()).items).toHaveLength(2);
      backend.expectNone('/api/uploads/interactive');
      expect(queue.items().map((i) => [i.name, i.state, i.message])).toEqual([['a', 'uploading', null], ['b', 'uploading', null]]);
    });

    it('goes on saving a file when the connection is back, without sending it again', async () => {
      await added('a');
      transfers[0].request.done();
      await tick();
      cut('/api/uploads/u-a');
      await tick(60_000);

      expect(rows()).toEqual([['finishing', waiting, false]]);
      backend.expectNone('/api/uploads/u-a');

      await reconnect();
      backend.expectOne('/api/uploads/u-a').flush({ uploadId: 'u-a', state: 'uploaded' });
      await tick();
      cut('/api/uploads/u-a/finalize');
      await tick(60_000);
      expect(rows()).toEqual([['finishing', waiting, false]]);

      await reconnect();
      backend.expectOne('/api/uploads/u-a').flush({ uploadId: 'u-a', state: 'committed', result: 'created', finalName: 'a' });
      await tick();

      expect(rows()).toEqual([['done', null, false]]);
      expect(completed).toEqual(['p1']);
      expect(transfers).toHaveLength(1);
      expect(transfers[0].starts).toBe(1);
      backend.expectNone('/api/uploads/interactive');
    });
  });

  it('says the local file could not be read', async () => {
    await added('a');
    transfers[0].request.failed({ status: 0, code: null, resumable: false, unreadable: true });
    await tick();

    expect(queue.items()[0].message).toBe('No se ha podido leer el fichero: se ha movido, borrado o cambiado');
    expect(queue.items()[0].canRetry).toBe(false);
  });

  it('does not say the Session ended when the token could not be renewed', async () => {
    await added('a');
    transfers[0].request.failed({ status: 401, code: null, resumable: true });
    await tick();

    expect(queue.items()[0].message).toBe('No se pudo conectar con el servidor');
    expect(queue.items()[0].canRetry).toBe(true);
  });

  describe('large folders (issue 0159)', () => {
    const names = (count: number) => Array.from({ length: count }, (_, i) => `f${i}`);
    const registration = () => backend.match('/api/uploads/interactive');
    const tooMany = { status: 429, statusText: 'x' };

    it('registers as the queue is consumed, a few batches ahead', async () => {
      queue.add('p1', files(...names(7)));
      await sendLimits({ maxBatchItems: 2 });
      await register();
      await register();
      await register();

      backend.expectNone('/api/uploads/interactive');
      expect(states()).toEqual(['uploading', 'uploading', 'uploading', 'queued', 'queued', 'queued', 'pending']);

      await finish('f0');
      backend.expectNone('/api/uploads/interactive');
      await finish('f1');
      expect((await register()).items).toHaveLength(1);
    });

    it('registers at most a hundred files at once', async () => {
      queue.add('p1', files(...names(150)));
      await sendLimits({ maxBatchItems: 1000 });

      expect((await register()).items).toHaveLength(100);
    });

    it('does not register what is paused until it is resumed', async () => {
      queue.add('p1', files('a'));
      queue.pauseAll();
      await sendLimits();

      backend.expectNone('/api/uploads/interactive');
      expect(states()).toEqual(['paused']);
      queue.resumeAll();
      await tick();
      await register();
      expect(states()).toEqual(['uploading']);
    });

    it('waits for room in the server as long as it takes, without failing', async () => {
      queue.add('p1', files('a'));
      await sendLimits();
      for (let i = 0; i < 12; i++) {
        const [request] = registration();
        expect(request, `attempt ${i + 1}`).toBeDefined();
        request.flush({ code: 'too_many_registered_uploads' }, tooMany);
        await tick(5000);
        expect(states()).toEqual(['pending']);
      }
      await register();

      expect(states()).toEqual(['uploading']);
    });

    it('waits Retry-After when asking the state or finalizing is rate limited, and goes on', async () => {
      await added('a');
      transfers[0].request.done();
      await tick();
      const limited = { status: 429, statusText: 'x', headers: { 'Retry-After': '20' } };
      for (let i = 0; i < 10; i++) {
        const [request] = backend.match('/api/uploads/u-a');
        expect(request, `attempt ${i + 1}`).toBeDefined();
        request.flush({ code: 'rate_limited' }, limited);
        await tick(19_999);
        backend.expectNone('/api/uploads/u-a');
        await tick(1);
      }
      backend.expectOne('/api/uploads/u-a').flush({ uploadId: 'u-a', state: 'uploaded' });
      await tick();
      backend.expectOne('/api/uploads/u-a/finalize').flush({ code: 'rate_limited' }, limited);
      await tick(20_000);
      backend.expectOne('/api/uploads/u-a').flush({ uploadId: 'u-a', state: 'uploaded' });
      await tick();
      backend.expectOne('/api/uploads/u-a/finalize').flush({ result: 'created' });
      await tick();
      backend.expectOne('/api/uploads/u-a').flush({ uploadId: 'u-a', state: 'committed', result: 'created', finalName: 'a' });
      await tick();

      expect(states()).toEqual(['done']);
    });

    it('reads the final name after finalizing', async () => {
      await added('a');
      await finish('a', { state: 'uploaded', result: undefined, finalName: undefined });
      backend.expectOne('/api/uploads/u-a/finalize').flush({ result: 'created' });
      await tick();
      backend.expectOne('/api/uploads/u-a').flush({ uploadId: 'u-a', state: 'committed', result: 'created', finalName: 'a (1)' });
      await tick();

      expect(queue.items()[0]).toMatchObject({ state: 'done', finalName: 'a (1)' });
    });

    it('sends a rate limited cancellation again', async () => {
      await added('a');
      queue.cancel(queue.items()[0].key);
      backend.expectOne('/api/uploads/u-a/cancel').flush({ code: 'rate_limited' }, { status: 429, statusText: 'x', headers: { 'Retry-After': '7' } });
      await tick(7000);

      backend.expectOne('/api/uploads/u-a/cancel').flush(null);
    });

    it('keeps the items that did not change when one advances', async () => {
      await added('a', 'b');
      const before = queue.items();

      transfers[0].request.progress(5);

      expect(queue.items()[0].sent).toBe(5);
      expect(queue.items()[1]).toBe(before[1]);
    });
  });
});
