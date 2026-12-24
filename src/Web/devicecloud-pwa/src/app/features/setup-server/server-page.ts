import { ChangeDetectionStrategy, Component } from '@angular/core';
import { AuthLayout } from '../../shared/ui/auth-layout';

/** «Conectar con tu servidor» (`/setup/server`, only in the Android app; pwa.md section 15.2). */
@Component({
  selector: 'app-server-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AuthLayout],
  template: '<app-auth-layout></app-auth-layout>',
})
export class ServerPage {}
