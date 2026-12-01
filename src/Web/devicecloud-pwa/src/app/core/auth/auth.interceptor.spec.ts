import { HttpClient, HttpContext, HttpErrorResponse, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ANONYMOUS_REQUEST } from '../../shared/api/identity-api';
import { flush } from './auth-testing';
import { authInterceptor } from './auth.interceptor';
import { AuthService } from './auth.service';

describe('authInterceptor', () => {
  let http: HttpClient;
  let backend: HttpTestingController;
  let auth: { getValidAccessToken: ReturnType<typeof vi.fn>; refresh: ReturnType<typeof vi.fn>; handleUnauthenticated: ReturnType<typeof vi.fn> };
  let token: string;

  beforeEach(() => {
    token = 'at-1';
    auth = {
      getValidAccessToken: vi.fn(async () => token),
      refresh: vi.fn(async () => {
        token = 'at-2';
        return true;
      }),
      handleUnauthenticated: vi.fn(),
    };
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: auth },
      ],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  function unauthorized() {
    return { status: 401, statusText: 'Unauthorized' };
  }

  it('adds the bearer to API requests', async () => {
    const response = new Promise((resolve) => http.get('/api/me').subscribe(resolve));
    await flush();
    const request = backend.expectOne('/api/me');
    expect(request.request.headers.get('Authorization')).toBe('Bearer at-1');
    request.flush({ id: '1' });
    await expect(response).resolves.toEqual({ id: '1' });
  });

  it('leaves anonymous requests and other URLs alone', async () => {
    http.post('/api/auth/login', {}, { context: new HttpContext().set(ANONYMOUS_REQUEST, true) }).subscribe({ error: () => undefined });
    http.get('/ngsw.json').subscribe();
    await flush();
    const login = backend.expectOne('/api/auth/login');
    expect(login.request.headers.has('Authorization')).toBe(false);
    login.flush({ code: 'invalid_credentials' }, unauthorized());
    const other = backend.expectOne('/ngsw.json');
    expect(other.request.headers.has('Authorization')).toBe(false);
    other.flush({});
    await flush();
    expect(auth.refresh).not.toHaveBeenCalled();
    expect(auth.handleUnauthenticated).not.toHaveBeenCalled();
  });

  it('refreshes once after a 401 and repeats the request with the new token', async () => {
    const response = new Promise((resolve) => http.get('/api/me').subscribe(resolve));
    await flush();
    backend.expectOne('/api/me').flush(null, unauthorized());
    await flush();
    const retry = backend.expectOne('/api/me');
    expect(retry.request.headers.get('Authorization')).toBe('Bearer at-2');
    retry.flush({ id: '1' });
    await expect(response).resolves.toEqual({ id: '1' });
    expect(auth.refresh).toHaveBeenCalledTimes(1);
  });

  it('signs out when the repeated request is rejected again', async () => {
    const response = new Promise((_, reject) => http.get('/api/me').subscribe({ error: reject }));
    await flush();
    backend.expectOne('/api/me').flush(null, unauthorized());
    await flush();
    backend.expectOne('/api/me').flush(null, unauthorized());
    await expect(response).rejects.toBeInstanceOf(HttpErrorResponse);
    expect(auth.refresh).toHaveBeenCalledTimes(1);
    expect(auth.handleUnauthenticated).toHaveBeenCalledTimes(1);
  });

  it('signs out when the refresh fails', async () => {
    auth.refresh.mockResolvedValue(false);
    const response = new Promise((_, reject) => http.get('/api/me').subscribe({ error: reject }));
    await flush();
    backend.expectOne('/api/me').flush(null, unauthorized());
    await expect(response).rejects.toMatchObject({ status: 401 });
    expect(auth.handleUnauthenticated).toHaveBeenCalledTimes(1);
  });

  it('does not refresh on other errors', async () => {
    const response = new Promise((_, reject) => http.get('/api/admin').subscribe({ error: reject }));
    await flush();
    backend.expectOne('/api/admin').flush({ code: 'insufficient_role' }, { status: 403, statusText: 'Forbidden' });
    await expect(response).rejects.toMatchObject({ status: 403 });
    expect(auth.refresh).not.toHaveBeenCalled();
  });
});
