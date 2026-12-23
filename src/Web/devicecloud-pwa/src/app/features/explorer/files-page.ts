import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ErrorNotifier } from '../../core/http/error-notifier';
import { Space, SpaceApi } from '../../shared/api/space-api';
import { Button } from '../../shared/ui/button';
import { formatBytes } from '../../shared/ui/format';

/** `/files`: a card per Espacio the caller can see, and «Compartido conmigo». */
@Component({
  selector: 'app-files-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, RouterLink],
  template: `
    <h1 i18n>Archivos</h1>
    @if (spaces(); as list) {
      <ul class="mt-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        @for (space of list; track space.id) {
          <li data-testid="space-card" class="dc-card">
            <h2><a class="dc-touch break-all" [routerLink]="['/files', space.rootNodeId]">{{ space.name }}</a></h2>
            <p class="dc-hint">
              @if (space.kind === 'personal') {
                <ng-container i18n>Espacio personal</ng-container>
              } @else {
                <ng-container i18n>Espacio compartido</ng-container>
              }
            </p>
            <p class="mt-2">{{ usage(space) }}</p>
            @if (space.usage.quotaBytes !== null) {
              <progress class="mt-1 h-2 w-full" max="100" [value]="space.usage.percent ?? 0" [attr.aria-label]="usageLabel(space)"></progress>
            }
          </li>
        }
        <li class="dc-card">
          <h2><a class="dc-touch" routerLink="/shared" i18n>Compartido conmigo</a></h2>
          <p class="dc-hint" i18n>Carpetas y archivos de otros a los que tienes acceso.</p>
        </li>
      </ul>
    } @else if (failed()) {
      <button dcButton variant="secondary" type="button" class="mt-3" (click)="load()" i18n>Reintentar</button>
    } @else {
      <p class="dc-hint mt-2" i18n>Cargando…</p>
    }
  `,
})
export class FilesPage {
  private readonly api = inject(SpaceApi);
  private readonly auth = inject(AuthService);
  private readonly errors = inject(ErrorNotifier);

  private readonly loaded = signal<readonly Space[] | null>(null);
  protected readonly failed = signal(false);
  /** The own personal Espacio first, then the other personal ones, then the shared ones; by name in each. */
  protected readonly spaces = computed(() => {
    const me = this.auth.user()?.id;
    const rank = (space: Space) => (space.kind !== 'personal' ? 2 : space.ownerUserId === me ? 0 : 1);
    const list = this.loaded();
    return list && [...list].sort((a, b) => rank(a) - rank(b) || a.name.localeCompare(b.name, 'es'));
  });

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.failed.set(false);
    try {
      this.loaded.set(await firstValueFrom(this.api.list()));
    } catch (error) {
      this.failed.set(true);
      this.errors.notify(error);
    }
  }

  protected usage({ usage }: Space): string {
    return usage.quotaBytes === null
      ? $localize`${formatBytes(usage.usedBytes)}:used: usados`
      : $localize`${formatBytes(usage.usedBytes)}:used: de ${formatBytes(usage.quotaBytes)}:quota:`;
  }

  protected usageLabel(space: Space): string {
    return $localize`Uso de ${space.name}:name:`;
  }
}
