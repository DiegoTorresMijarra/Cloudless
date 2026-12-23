import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { Setting, SettingsApi } from '../../../shared/api/settings-api';
import { Button } from '../../../shared/ui/button';
import { FormError } from '../../../shared/ui/form-error';
import { SettingCard } from './setting-card';

/** Modules of the catalog in the order of the screen; one the PWA does not know goes last with its own name. */
const MODULES: Readonly<Record<string, string>> = {
  Storage: $localize`Almacenamiento`,
  Identity: $localize`Cuentas`,
  Ingest: $localize`Subidas`,
  Backup: $localize`Copias de seguridad`,
};

/** `/admin/settings`: the business settings grouped by module (issue 0167). */
@Component({
  selector: 'app-settings-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Button, FormError, SettingCard],
  template: `
    <p><a i18n routerLink="/admin">Volver a Administración</a></p>
    <h1 i18n class="mt-2">Ajustes</h1>
    <p role="status" class="dc-hint mt-2">{{ status() }}</p>

    <div class="mt-4">
      <app-form-error [message]="error()" />
      @if (error()) {
        <button i18n dcButton variant="secondary" type="button" class="mt-2" (click)="load()">Reintentar</button>
      }
    </div>

    <div class="flex flex-col gap-8" [attr.aria-busy]="settings() === null && !error()">
      @for (group of groups(); track group.module) {
        <section>
          <h2>{{ group.title }}</h2>
          <div class="mt-3 flex flex-col gap-3">
            @for (setting of group.settings; track setting.key) {
              <app-setting-card [setting]="setting" [reload]="reload" (announce)="status.set($event)" />
            }
          </div>
        </section>
      }
    </div>
  `,
})
export class SettingsPage implements OnInit {
  private readonly api = inject(SettingsApi);

  protected readonly settings = signal<Setting[] | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly status = signal('');

  protected readonly groups = computed(() => {
    const settings = this.settings() ?? [];
    const known = Object.keys(MODULES);
    const modules = [...new Set([...known, ...settings.map((setting) => setting.module)])];
    return modules
      .map((module) => ({ module, title: MODULES[module] ?? module, settings: settings.filter((setting) => setting.module === module) }))
      .filter((group) => group.settings.length > 0);
  });

  ngOnInit(): void {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    try {
      this.settings.set(await firstValueFrom(this.api.list()));
    } catch (failure) {
      this.error.set(describeError(toApiError(failure)));
    }
  }

  protected readonly reload = (): Promise<void> => this.load();
}
