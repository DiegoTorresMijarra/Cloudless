import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Router, RouterOutlet } from '@angular/router';
import { ShellError } from './features/setup-server/shell-error';
import { DEVICE_CLOUD_BACKUP, SHELL } from './shared/native/shell';
import { AuthService } from './core/auth/auth.service';
import { followShellNavigation } from './shared/native/shell-navigation';

@Component({
  imports: [RouterOutlet, ShellError],
  selector: 'app-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './app.html',
})
export class App {
  protected readonly shell = inject(SHELL);

  constructor() {
    if (this.shell.native && !this.shell.failure)
      followShellNavigation(inject(DEVICE_CLOUD_BACKUP), inject(Router), inject(AuthService));
  }
}
