import { HttpErrorResponse, HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { tap } from 'rxjs';
import { isNoResponse } from '../http/api-error';
import { ConnectivityService } from './connectivity.service';

/** Tells ConnectivityService whether each request got an answer. */
export const connectivityInterceptor: HttpInterceptorFn = (request, next) => {
  const connectivity = inject(ConnectivityService);
  return next(request).pipe(
    tap({
      next: (event) => {
        if (event instanceof HttpResponse) connectivity.reportResponse();
      },
      error: (error: unknown) => {
        if (!(error instanceof HttpErrorResponse)) return;
        if (isNoResponse(error.status, error.error)) connectivity.reportNoResponse();
        else connectivity.reportResponse();
      },
    }),
  );
};
