import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { ShellError } from './features/setup-server/shell-error';
import { SHELL } from './shared/native/shell';

@Component({
  imports: [RouterOutlet, ShellError],
  selector: 'app-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './app.html',
})
export class App {
  protected readonly shell = inject(SHELL);
}
