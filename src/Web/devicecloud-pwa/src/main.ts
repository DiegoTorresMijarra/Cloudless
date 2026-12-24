import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { readShell } from './app/shared/native/shell';
import { App } from './app/app';

readShell()
  .then((shell) => bootstrapApplication(App, appConfig(shell)))
  .catch((err) => console.error(err));
