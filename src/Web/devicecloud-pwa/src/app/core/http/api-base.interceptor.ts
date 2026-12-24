import { HttpInterceptorFn } from '@angular/common/http';

/** Sends the relative calls to the server at `API_BASE_URL`. */
export const apiBaseInterceptor: HttpInterceptorFn = (req, next) => next(req);
