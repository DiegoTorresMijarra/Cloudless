import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { connectivityInterceptor } from './connectivity.interceptor';
import { ConnectivityService } from './connectivity.service';

describe('ConnectivityService (issue 0153)', () => {
  let http: HttpTestingController;
  let service: ConnectivityService;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([connectivityInterceptor])), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    service = TestBed.inject(ConnectivityService);
  });

  afterEach(() => {
    window.dispatchEvent(new Event('online'));
    vi.useRealTimers();
  });

  const request = () => TestBed.inject(HttpClient).get('/api/x').subscribe({ error: () => undefined });
  const fail = (status: number, body: object | null = null) => {
    request();
    if (status === 0) http.expectOne('/api/x').error(new ProgressEvent('error'));
    else http.expectOne('/api/x').flush(body, { status, statusText: 'x' });
  };

  it('starts online', () => {
    expect(service.online()).toBe(true);
  });

  it('follows the offline and online events of the browser', () => {
    window.dispatchEvent(new Event('offline'));
    expect(service.online()).toBe(false);
    window.dispatchEvent(new Event('online'));
    expect(service.online()).toBe(true);
  });

  it('is offline after a request without response', () => {
    fail(0);
    expect(service.online()).toBe(false);
  });

  it('is offline after the empty 504 the service worker answers without network', () => {
    fail(504);
    expect(service.online()).toBe(false);
  });

  it('stays online after an error answered by the server', () => {
    fail(500, { code: 'x' });
    fail(504, { code: 'x' });
    expect(service.online()).toBe(true);
  });

  it('is online again as soon as a request is answered', () => {
    fail(0);
    request();
    http.expectOne('/api/x').flush({});
    expect(service.online()).toBe(true);
  });

  it('asks the server while it does not answer, so the band does not stay for ever', () => {
    fail(0);
    vi.advanceTimersByTime(5000);
    http.expectOne('/api/setup/status').error(new ProgressEvent('error'));
    expect(service.online()).toBe(false);
    vi.advanceTimersByTime(5000);
    http.expectOne('/api/setup/status').flush({ setupRequired: false });
    expect(service.online()).toBe(true);
    vi.advanceTimersByTime(60_000);
    http.expectNone('/api/setup/status');
  });

  it('does not ask while the browser says there is no network', () => {
    window.dispatchEvent(new Event('offline'));
    fail(0);
    vi.advanceTimersByTime(60_000);
    http.expectNone('/api/setup/status');
  });
});
