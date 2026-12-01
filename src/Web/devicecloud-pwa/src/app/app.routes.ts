import { Routes } from '@angular/router';
import { adminGuard, authGuard, setupGuard, setupPageGuard } from './core/auth/guards';

/** Routes of the authentication shell (issue 0035); pwa.md section 3. */
export const routes: Routes = [
  {
    path: 'setup',
    title: 'Primer arranque · Device Cloud',
    canActivate: [setupPageGuard],
    loadComponent: () => import('./features/setup/setup-page').then((m) => m.SetupPage),
  },
  {
    path: 'login',
    title: 'Iniciar sesión · Device Cloud',
    canActivate: [setupGuard],
    loadComponent: () => import('./features/login/login-page').then((m) => m.LoginPage),
  },
  {
    path: 'auth/callback',
    title: 'Iniciando sesión · Device Cloud',
    loadComponent: () => import('./features/auth-callback/auth-callback-page').then((m) => m.AuthCallbackPage),
  },
  {
    path: 'invitation',
    title: 'Invitación · Device Cloud',
    loadComponent: () => import('./features/invitation/invitation-page').then((m) => m.InvitationPage),
  },
  {
    path: '',
    canActivate: [authGuard],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      {
        path: '',
        pathMatch: 'full',
        title: 'Inicio · Device Cloud',
        loadComponent: () => import('./features/home/home-page').then((m) => m.HomePage),
      },
      {
        path: 'account',
        title: 'Tu cuenta · Device Cloud',
        loadComponent: () => import('./features/account/account-page').then((m) => m.AccountPage),
      },
      {
        path: 'admin',
        title: 'Administración · Device Cloud',
        canActivate: [adminGuard],
        children: [
          { path: '', loadComponent: () => import('./features/admin/admin-page').then((m) => m.AdminPage) },
          {
            path: 'users',
            title: 'Usuarios · Device Cloud',
            loadComponent: () => import('./features/admin/users/users-page').then((m) => m.UsersPage),
          },
          {
            path: 'users/new',
            title: 'Nuevo usuario · Device Cloud',
            loadComponent: () => import('./features/admin/users/user-create-page').then((m) => m.UserCreatePage),
          },
          {
            path: 'users/:id',
            title: 'Usuario · Device Cloud',
            loadComponent: () => import('./features/admin/users/user-detail-page').then((m) => m.UserDetailPage),
          },
          { path: '**', redirectTo: '' },
        ],
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
