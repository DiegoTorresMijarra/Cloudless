import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { API_BASE_URL } from '../../shared/api/api-base-url';

/** The paths of the server; anything else (the files of the PWA) stays where the page is. */
const SERVER_PATH = /^\/(api|connect|uploads|\.well-known)(\/|\?|$)/;

/** Sends the relative calls to the server at `API_BASE_URL`. Last of the chain: the others see the relative path. */
export const apiBaseInterceptor: HttpInterceptorFn = (req, next) => {
  const base = inject(API_BASE_URL);
  return next(base && SERVER_PATH.test(req.url) ? req.clone({ url: base + req.url }) : req);
};
