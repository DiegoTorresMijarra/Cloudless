import { Routes } from '@angular/router';

export const DEV_ROUTES: Routes = [
  {
    path: 'dev/components',
    title: $localize`Componentes · Device Cloud`,
    loadComponent: () => import('./components-page').then((m) => m.ComponentsPage),
  },
];
