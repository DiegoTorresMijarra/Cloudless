import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, isDevMode, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideServiceWorker } from '@angular/service-worker';
import { appRoutes } from './app.routes';
import { provideDeviceCloudAuth } from './core/auth/auth-config';
import { authInterceptor } from './core/auth/auth.interceptor';
import { connectivityInterceptor } from './core/connectivity/connectivity.interceptor';
import { apiBaseInterceptor } from './core/http/api-base.interceptor';
import { retryInterceptor } from './core/http/retry.interceptor';
import { serviceWorkerScriptUrl } from './core/service-worker-script';
import { SHELL, ShellState } from './shared/native/shell';

export function serviceWorkerEnabled(shell: ShellState, devMode: boolean): boolean {
  // The APK carries the files of the PWA: nothing to cache (app-android.md section 3.1).
  return !shell.native && !devMode;
}

export const appConfig = (shell: ShellState): ApplicationConfig => ({
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(appRoutes(shell)),
    provideHttpClient(withInterceptors([retryInterceptor, authInterceptor, connectivityInterceptor, apiBaseInterceptor])),
    ...provideDeviceCloudAuth(window.location.origin, shell),
    { provide: SHELL, useValue: shell },
    // Through the devicecloud-sw Trusted Types policy (pwa.md section 12). The app has no service worker and the CSP
    // of its shell does not allow the policy, so there it is not even created (app-android.md section 3.2).
    ...(shell.native
      ? []
      : [
          provideServiceWorker(serviceWorkerScriptUrl(), {
            enabled: serviceWorkerEnabled(shell, isDevMode()),
            registrationStrategy: 'registerWhenStable:30000',
          }),
        ]),
  ],
});
