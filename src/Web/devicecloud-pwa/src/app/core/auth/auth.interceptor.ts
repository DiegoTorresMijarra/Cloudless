import { HttpErrorResponse, HttpHandlerFn, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, from, switchMap, throwError } from 'rxjs';
import { API_BASE_URL } from '../../shared/api/api-base-url';
import { ANONYMOUS_REQUEST } from '../../shared/api/identity-api';
import { AuthService } from './auth.service';

/** The path of a URL of the configured server, compared by exact origin (never by prefix); otherwise the URL. */
function pathAt(url: string, baseUrl: string): string {
  if (!baseUrl || !URL.canParse(url)) return url;
  const target = new URL(url);
  return target.origin === new URL(baseUrl).origin ? target.pathname : url;
}

/** Only the API of the server gets the bearer: never another host, never the OIDC endpoints. */
function isApiRequest(req: HttpRequest<unknown>, baseUrl: string): boolean {
  return pathAt(req.url, baseUrl).startsWith('/api/') && !req.context.get(ANONYMOUS_REQUEST);
}

function withBearer(req: HttpRequest<unknown>, token: string | null): HttpRequest<unknown> {
  return token ? req.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : req;
}

/**
 * Adds the access token to API requests; on a 401 refreshes once (coordinated across tabs) and repeats the request.
 * A second 401, or a failed refresh, ends the session in the PWA (pwa.md section 6).
 */
export const authInterceptor: HttpInterceptorFn = (req: HttpRequest<unknown>, next: HttpHandlerFn) => {
  if (!isApiRequest(req, inject(API_BASE_URL))) return next(req);
  const auth = inject(AuthService);

  return from(auth.getValidAccessToken()).pipe(
    switchMap((token) => next(withBearer(req, token))),
    catchError((error: unknown) => {
      if (!(error instanceof HttpErrorResponse) || error.status !== 401) return throwError(() => error);
      return from(auth.refresh()).pipe(
        switchMap((refreshed) => {
          if (!refreshed) {
            auth.handleUnauthenticated();
            return throwError(() => error);
          }
          return from(auth.getValidAccessToken()).pipe(
            switchMap((token) => next(withBearer(req, token))),
            catchError((retryError: unknown) => {
              if (retryError instanceof HttpErrorResponse && retryError.status === 401) auth.handleUnauthenticated();
              return throwError(() => retryError);
            }),
          );
        }),
      );
    }),
  );
};
