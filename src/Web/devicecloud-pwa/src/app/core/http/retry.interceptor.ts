import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { retry, throwError, timer } from 'rxjs';

const MAX_RETRIES = 3;
/** A longer Retry-After is not waited for: the screen shows the error with the wait instead. */
const MAX_RETRY_AFTER_SECONDS = 30;

/**
 * Repeats idempotent reads that got no response or a 429/503, up to three times (pwa.md section 2.4). The wait is
 * `Retry-After` when the server sends it, and 1, 2 and 4 seconds otherwise. Mutations are never repeated.
 */
export const retryInterceptor: HttpInterceptorFn = (request, next) => {
  if (request.method !== 'GET' && request.method !== 'HEAD') return next(request);
  return next(request).pipe(
    retry({
      count: MAX_RETRIES,
      delay: (error: unknown, attempt) => {
        if (!(error instanceof HttpErrorResponse) || ![0, 429, 503].includes(error.status)) {
          return throwError(() => error);
        }
        const header = error.headers.get('Retry-After');
        const seconds = header !== null && /^\d+$/.test(header) ? Number(header) : null;
        if (seconds !== null && seconds > MAX_RETRY_AFTER_SECONDS) return throwError(() => error);
        return timer(seconds !== null ? seconds * 1000 : 1000 * 2 ** (attempt - 1));
      },
    }),
  );
};
