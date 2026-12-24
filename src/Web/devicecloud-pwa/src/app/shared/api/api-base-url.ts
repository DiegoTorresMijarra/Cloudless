import { InjectionToken, inject } from '@angular/core';
import { SHELL } from '../native/shell';

/** Prefix of every call to the server: '' in the browser, the configured server in the Android app. */
export const API_BASE_URL = new InjectionToken<string>('API_BASE_URL', { providedIn: 'root', factory: () => inject(SHELL).apiBaseUrl });
