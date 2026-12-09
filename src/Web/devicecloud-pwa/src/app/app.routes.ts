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
        path: 'devices',
        title: 'Dispositivos · Device Cloud',
        loadComponent: () => import('./features/devices/devices-page').then((m) => m.DevicesPage),
      },
      {
        path: 'tokens',
        title: 'Tokens · Device Cloud',
        loadComponent: () => import('./features/tokens/tokens-page').then((m) => m.TokensPage),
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
          {
            path: 'users/:id/devices',
            title: 'Dispositivos de un usuario · Device Cloud',
            loadComponent: () => import('./features/admin/users/user-devices-page').then((m) => m.UserDevicesPage),
          },
          {
            path: 'users/:id/tokens',
            title: 'Tokens de un usuario · Device Cloud',
            loadComponent: () => import('./features/admin/users/user-tokens-page').then((m) => m.UserTokensPage),
          },
          {
            path: 'groups',
            title: 'Grupos · Device Cloud',
            loadComponent: () => import('./features/admin/groups/groups-page').then((m) => m.GroupsPage),
          },
          {
            path: 'groups/:id',
            title: 'Grupo · Device Cloud',
            loadComponent: () => import('./features/admin/groups/group-detail-page').then((m) => m.GroupDetailPage),
          },
          {
            path: 'assignments',
            title: 'Mis asignaciones · Device Cloud',
            loadComponent: () => import('./features/admin/assignments/my-assignments-page').then((m) => m.MyAssignmentsPage),
          },
          { path: '**', redirectTo: '' },
        ],
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
