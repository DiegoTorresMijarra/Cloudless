import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { ErrorNotifier } from '../../core/http/error-notifier';
import { NodeAction } from '../../shared/api/node-api';
import { SharedItem, SpaceApi } from '../../shared/api/space-api';
import { Button } from '../../shared/ui/button';
import { NodeIcon } from './node-icon';

/** Items loaded without being asked; beyond them there is «Cargar más». */
const AUTO_ITEMS = 30;

const ACTION_NAMES: Record<NodeAction, string> = {
  read: $localize`Ver`,
  write: $localize`Escribir`,
  delete: $localize`Borrar`,
  restore: $localize`Restaurar`,
  move: $localize`Mover`,
  history: $localize`Ver versiones`,
  share: $localize`Compartir`,
  admin: $localize`Administrar`,
  'backup.manage': $localize`Gestionar copias`,
  'token.issue': $localize`Emitir tokens`,
};

/** `/shared`: «Compartido conmigo», the access received on other people's Espacios. */
@Component({
  selector: 'app-shared-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, NodeIcon, RouterLink],
  template: `
    <a class="dc-touch" routerLink="/files" i18n>Archivos</a>
    <h1 i18n>Compartido conmigo</h1>
    <ul class="mt-4">
      @for (item of items(); track item.nodeId) {
        <li data-testid="shared-row" class="flex items-center gap-3 border-b border-gray-200 py-2 dark:border-gray-800">
          <app-node-icon [kind]="item.kind" />
          <div class="min-w-0">
            <a class="flex min-h-11 items-center break-all" [routerLink]="['/files', item.nodeId]">{{ item.name }}</a>
            <p class="dc-hint">{{ via(item) }}</p>
            <p class="dc-hint">{{ actions(item) }}</p>
          </div>
        </li>
      }
    </ul>
    @if (loading()) {
      <p class="dc-hint mt-2" i18n>Cargando…</p>
    } @else if (failed()) {
      <button dcButton variant="secondary" type="button" class="mt-3" (click)="load()" i18n>Reintentar</button>
    } @else if (cursor() !== null) {
      <button dcButton variant="secondary" type="button" class="mt-3" (click)="load()" i18n>Cargar más</button>
    } @else if (items().length === 0) {
      <p class="dc-hint" i18n>Nadie ha compartido nada contigo.</p>
    }
  `,
})
export class SharedPage {
  private readonly api = inject(SpaceApi);
  private readonly errors = inject(ErrorNotifier);

  protected readonly items = signal<readonly SharedItem[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly failed = signal(false);

  constructor() {
    void this.load();
  }

  /** Follows the cursor until there is enough to read: a page may come short or empty. */
  protected async load(): Promise<void> {
    if (this.loading()) return;
    this.loading.set(true);
    this.failed.set(false);
    const wanted = this.items().length + AUTO_ITEMS;
    try {
      do {
        const page = await firstValueFrom(this.api.sharedWithMe(this.cursor()));
        this.items.update((items) => [...items, ...page.items]);
        this.cursor.set(page.nextCursor);
      } while (this.cursor() !== null && this.items().length < wanted);
    } catch (error) {
      if (toApiError(error).code === 'invalid_cursor') {
        this.items.set([]);
        this.cursor.set(null);
      }
      this.failed.set(true);
      this.errors.notify(error);
    } finally {
      this.loading.set(false);
    }
  }

  protected via(item: SharedItem): string {
    return item.via.type === 'group'
      ? $localize`Por el grupo ${item.via.name}:name:`
      : $localize`Compartido contigo`;
  }

  protected actions(item: SharedItem): string {
    return $localize`Puedes: ${item.actions.map((a) => ACTION_NAMES[a] ?? a).join(', ')}:actions:`;
  }
}
