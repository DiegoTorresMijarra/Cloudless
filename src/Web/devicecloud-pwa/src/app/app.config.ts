import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, isDevMode, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideServiceWorker } from '@angular/service-worker';
import { routes } from './app.routes';
import { provideDeviceCloudAuth } from './core/auth/auth-config';
import { authInterceptor } from './core/auth/auth.interceptor';
import { connectivityInterceptor } from './core/connectivity/connectivity.interceptor';
import { retryInterceptor } from './core/http/retry.interceptor';
import { serviceWorkerScriptUrl } from './core/service-worker-script';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    provideHttpClient(withInterceptors([retryInterceptor, authInterceptor, connectivityInterceptor])),
    ...provideDeviceCloudAuth(),
    // Through the devicecloud-sw Trusted Types policy (pwa.md section 12).
    provideServiceWorker(serviceWorkerScriptUrl(), {
      enabled: !isDevMode(),
      registrationStrategy: 'registerWhenStable:30000',
    }),
  ],
};
