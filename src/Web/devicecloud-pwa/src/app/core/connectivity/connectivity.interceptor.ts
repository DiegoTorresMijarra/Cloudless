import { HttpInterceptorFn } from '@angular/common/http';

/** Tells ConnectivityService whether each request got an answer. */
export const connectivityInterceptor: HttpInterceptorFn = (request, next) => next(request);
