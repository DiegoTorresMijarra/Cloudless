import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { retryInterceptor } from './retry.interceptor';

describe('retryInterceptor (pwa.md section 2.4)', () => {
  let http: HttpClient;
  let server: HttpTestingController;
  let result: unknown;
  let failure: unknown;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([retryInterceptor])), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpClient);
    server = TestBed.inject(HttpTestingController);
    result = failure = undefined;
  });
  afterEach(() => vi.useRealTimers());

  const observer = { next: (v: unknown) => (result = v), error: (e: unknown) => (failure = e) };
  const fail = (status: number, headers: Record<string, string> = {}) =>
    server.expectOne('/api/x').flush(null, { status, statusText: 'x', headers });

  it.each([429, 503])('repeats a read after a %i, waiting for Retry-After', async (status) => {
    http.get('/api/x').subscribe(observer);
    fail(status, { 'Retry-After': '5' });
    await vi.advanceTimersByTimeAsync(4999);
    server.expectNone('/api/x');
    await vi.advanceTimersByTimeAsync(1);
    server.expectOne('/api/x').flush('ok');
    expect(result).toBe('ok');
  });

  it('gives up after three retries with increasing waits', async () => {
    http.get('/api/x').subscribe(observer);
    for (const wait of [1000, 2000, 4000]) {
      server.expectOne('/api/x').error(new ProgressEvent('error'));
      await vi.advanceTimersByTimeAsync(wait - 1);
      server.expectNone('/api/x');
      await vi.advanceTimersByTimeAsync(1);
    }
    server.expectOne('/api/x').error(new ProgressEvent('error'));
    await vi.advanceTimersByTimeAsync(60_000);
    server.expectNone('/api/x');
    expect(failure).toBeDefined();
  });

  it('does not repeat mutations nor other statuses', async () => {
    http.post('/api/x', {}).subscribe(observer);
    fail(503);
    http.get('/api/x').subscribe(observer);
    fail(500);
    await vi.advanceTimersByTimeAsync(60_000);
    server.expectNone('/api/x');
  });
});
