import { HttpInterceptorFn } from '@angular/common/http';

export const retryInterceptor: HttpInterceptorFn = (request, next) => next(request);
