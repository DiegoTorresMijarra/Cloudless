import { Routes } from '@angular/router';
import { adminGuard, authGuard, setupGuard, setupPageGuard, superadminGuard } from './core/auth/guards';
import { DEV_ROUTES } from './dev/dev.routes';
import { ShellState } from './shared/native/shell';

/** Only in the Android app (pwa.md section 15.2). */
const serverRoute = {
  path: 'setup/server',
  title: $localize`Conectar con tu servidor · Device Cloud`,
  loadComponent: () => import('./features/setup-server/server-page').then((m) => m.ServerPage),
};

/** Unlinking this phone only, with no Session: the one way out when the old server is gone (Q148.2). */
const localUnlinkRoute = {
  path: 'setup/server/unlink',
  title: $localize`Desvincular este móvil · Device Cloud`,
  loadComponent: () => import('./features/this-device/unlink-local-page').then((m) => m.UnlinkLocalPage),
};

/** «Este móvil», inside the shell and only in the Android app (pwa.md section 15.2). */
const thisDeviceRoutes: Routes = [
  {
    path: 'this-device',
    title: $localize`Este móvil · Device Cloud`,
    loadComponent: () => import('./features/this-device/this-device-page').then((m) => m.ThisDevicePage),
  },
  {
    path: 'this-device/link',
    title: $localize`Vincular este móvil · Device Cloud`,
    loadComponent: () => import('./features/this-device/link-device-page').then((m) => m.LinkDevicePage),
  },
  {
    path: 'this-device/unlink',
    title: $localize`Desvincular este móvil · Device Cloud`,
    loadComponent: () => import('./features/this-device/unlink-device-page').then((m) => m.UnlinkDevicePage),
  },
];

/** Routes of the application; pwa.md section 3. */
export const routes: Routes = [
  {
    path: 'setup',
    title: $localize`Primer arranque · Device Cloud`,
    canActivate: [setupPageGuard],
    loadComponent: () => import('./features/setup/setup-page').then((m) => m.SetupPage),
  },
  {
    path: 'login',
    title: $localize`Iniciar sesión · Device Cloud`,
    canActivate: [setupGuard],
    loadComponent: () => import('./features/login/login-page').then((m) => m.LoginPage),
  },
  {
    path: 'auth/callback',
    title: $localize`Iniciando sesión · Device Cloud`,
    loadComponent: () => import('./features/auth-callback/auth-callback-page').then((m) => m.AuthCallbackPage),
  },
  {
    path: 'invitation',
    title: $localize`Invitación · Device Cloud`,
    loadComponent: () => import('./features/invitation/invitation-page').then((m) => m.InvitationPage),
  },
  {
    path: 'consent',
    title: $localize`Autorizar una aplicación · Device Cloud`,
    loadComponent: () => import('./features/consent/consent-page').then((m) => m.ConsentPage),
  },
  ...DEV_ROUTES,
  {
    path: '',
    canActivate: [authGuard],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'files' },
      {
        path: 'files',
        title: $localize`Archivos · Device Cloud`,
        loadComponent: () => import('./features/explorer/files-page').then((m) => m.FilesPage),
      },
      {
        path: 'files/:nodeId',
        title: $localize`Archivos · Device Cloud`,
        loadComponent: () => import('./features/explorer/folder-page').then((m) => m.FolderPage),
      },
      {
        path: 'files/:nodeId/search',
        title: $localize`Buscar · Device Cloud`,
        loadComponent: () => import('./features/explorer/search-page').then((m) => m.SearchPage),
      },
      {
        path: 'files/:nodeId/trash',
        title: $localize`Papelera · Device Cloud`,
        loadComponent: () => import('./features/explorer/trash-page').then((m) => m.TrashPage),
      },
      {
        path: 'shared',
        title: $localize`Compartido conmigo · Device Cloud`,
        loadComponent: () => import('./features/explorer/shared-page').then((m) => m.SharedPage),
      },
      {
        path: 'devices/:deviceId/jobs',
        title: $localize`Copias · Device Cloud`,
        loadComponent: () => import('./features/devices/device-jobs-page').then((m) => m.DeviceJobsPage),
      },
      {
        path: 'jobs/:jobId',
        title: $localize`Ejecuciones · Device Cloud`,
        loadComponent: () => import('./features/devices/job-page').then((m) => m.JobPage),
      },
      {
        path: 'runs/:runId',
        title: $localize`Ejecución · Device Cloud`,
        loadComponent: () => import('./features/devices/run-page').then((m) => m.RunPage),
      },
      {
        path: 'devices/install',
        title: $localize`Instalar el agente · Device Cloud`,
        loadComponent: () => import('./features/devices/install-page').then((m) => m.InstallPage),
      },
      {
        path: 'devices',
        title: $localize`Dispositivos · Device Cloud`,
        loadComponent: () => import('./features/devices/devices-page').then((m) => m.DevicesPage),
      },
      {
        path: 'tokens',
        title: $localize`Tokens · Device Cloud`,
        loadComponent: () => import('./features/tokens/tokens-page').then((m) => m.TokensPage),
      },
      {
        path: 'approvals',
        title: $localize`Aprobaciones · Device Cloud`,
        loadComponent: () => import('./features/approvals/approvals-page').then((m) => m.ApprovalsPage),
      },
      {
        path: 'approvals/:id',
        title: $localize`Solicitud · Device Cloud`,
        loadComponent: () => import('./features/approvals/approval-page').then((m) => m.ApprovalPage),
        canDeactivate: [(page: { canLeave(): boolean | Promise<boolean> }) => page.canLeave()],
      },
      {
        path: 'account',
        title: $localize`Tu cuenta · Device Cloud`,
        loadComponent: () => import('./features/account/account-page').then((m) => m.AccountPage),
      },
      {
        path: 'account/connections',
        title: $localize`Conexiones de IA · Device Cloud`,
        loadComponent: () => import('./features/connections/connections-page').then((m) => m.ConnectionsPage),
      },
      {
        path: 'admin',
        title: $localize`Administración · Device Cloud`,
        canActivate: [adminGuard],
        children: [
          { path: '', loadComponent: () => import('./features/admin/admin-page').then((m) => m.AdminPage) },
          {
            path: 'users',
            title: $localize`Usuarios · Device Cloud`,
            loadComponent: () => import('./features/admin/users/users-page').then((m) => m.UsersPage),
          },
          {
            path: 'users/new',
            title: $localize`Nuevo usuario · Device Cloud`,
            loadComponent: () => import('./features/admin/users/user-create-page').then((m) => m.UserCreatePage),
          },
          {
            path: 'users/:id',
            title: $localize`Usuario · Device Cloud`,
            loadComponent: () => import('./features/admin/users/user-detail-page').then((m) => m.UserDetailPage),
          },
          {
            path: 'users/:id/devices',
            title: $localize`Dispositivos de un usuario · Device Cloud`,
            loadComponent: () => import('./features/admin/users/user-devices-page').then((m) => m.UserDevicesPage),
          },
          {
            path: 'users/:id/tokens',
            title: $localize`Tokens de un usuario · Device Cloud`,
            loadComponent: () => import('./features/admin/users/user-tokens-page').then((m) => m.UserTokensPage),
          },
          {
            path: 'groups',
            title: $localize`Grupos · Device Cloud`,
            loadComponent: () => import('./features/admin/groups/groups-page').then((m) => m.GroupsPage),
          },
          {
            path: 'groups/:id',
            title: $localize`Grupo · Device Cloud`,
            loadComponent: () => import('./features/admin/groups/group-detail-page').then((m) => m.GroupDetailPage),
          },
          {
            path: 'assignments',
            title: $localize`Mis asignaciones · Device Cloud`,
            loadComponent: () => import('./features/admin/assignments/my-assignments-page').then((m) => m.MyAssignmentsPage),
          },
          {
            path: 'spaces',
            title: $localize`Espacios · Device Cloud`,
            loadComponent: () => import('./features/admin/spaces/spaces-page').then((m) => m.SpacesPage),
          },
          {
            path: 'spaces/:id',
            title: $localize`Espacio · Device Cloud`,
            loadComponent: () => import('./features/admin/spaces/space-detail-page').then((m) => m.SpaceDetailPage),
          },
          {
            path: 'quotas',
            title: $localize`Cuotas · Device Cloud`,
            loadComponent: () => import('./features/admin/quotas/quotas-page').then((m) => m.QuotasPage),
          },
          {
            path: 'audit',
            title: $localize`Auditoría · Device Cloud`,
            data: { heading: $localize`Auditoría` },
            loadComponent: () => import('./features/admin/audit/audit-page').then((m) => m.AuditPage),
          },
          {
            path: 'settings',
            title: $localize`Ajustes · Device Cloud`,
            canActivate: [superadminGuard],
            data: { heading: $localize`Ajustes` },
            loadComponent: () =>
              import('./features/admin/settings/settings-page').then((m) => m.SettingsPage),
          },
          {
            path: 'health',
            title: $localize`Salud · Device Cloud`,
            canActivate: [superadminGuard],
            loadComponent: () => import('./features/admin/health/health-page').then((m) => m.HealthPage),
          },
          {
            path: 'oauth-clients',
            title: $localize`Clientes OAuth · Device Cloud`,
            canDeactivate: [(page: { canLeave(): boolean | Promise<boolean> }) => page.canLeave()],
            canActivate: [superadminGuard],
            loadComponent: () =>
              import('./features/admin/oauth-clients/oauth-clients-page').then((m) => m.OAuthClientsPage),
          },
          { path: '**', redirectTo: '' },
        ],
      },
    ],
  },
  { path: '**', redirectTo: '' },
];

/** The routes of this start: the Android app without a server only shows «Conectar con tu servidor». */
export function appRoutes(shell: ShellState): Routes {
  if (!shell.native) return routes;
  // Nothing to route: the root component shows the error instead of the outlet.
  if (shell.failure) return [{ path: '**', children: [] }];
  if (!shell.configured) return [serverRoute, { path: '**', redirectTo: serverRoute.path }];
  const withThisDevice = routes.map((route) =>
    route.path === '' && route.children ? { ...route, children: [...thisDeviceRoutes, ...route.children] } : route,
  );
  return [serverRoute, localUnlinkRoute, ...withThisDevice];
}
