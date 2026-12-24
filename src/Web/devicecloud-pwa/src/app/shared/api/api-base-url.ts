import { InjectionToken, inject } from '@angular/core';
import { SHELL } from '../native/shell';

/** Prefix of every call to the server: '' in the browser, the configured server in the Android app. */
export const API_BASE_URL = new InjectionToken<string>('API_BASE_URL', { providedIn: 'root', factory: () => inject(SHELL).apiBaseUrl });

/** A URL that the server returned relative to itself (a ticket), made to point at it. */
export function serverUrl(baseUrl: string, url: string): string {
  return url.startsWith('/') && !url.startsWith('//') ? baseUrl + url : url;
}
