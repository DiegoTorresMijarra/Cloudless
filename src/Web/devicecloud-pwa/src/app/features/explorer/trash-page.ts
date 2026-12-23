import { LiveAnnouncer } from '@angular/cdk/a11y';
import { ListRange } from '@angular/cdk/collections';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { NodeAction, NodeApi, NodeDetail } from '../../shared/api/node-api';
import { SpaceApi } from '../../shared/api/space-api';
import { TrashApi, TrashEntry } from '../../shared/api/trash-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Button } from '../../shared/ui/button';
import { BytesPipe, DateTimePipe } from '../../shared/ui/format';
import { Menu, MenuItem } from '../../shared/ui/menu';
import { VirtualList, VirtualListItem } from '../../shared/ui/virtual-list';
import { AuthorNames, Authors, authorLabel } from './authors';
import { isSpaceRoot } from './crumbs';
import { NameDialog, NameDialogData } from './name-dialog';
import { NodeIcon } from './node-icon';
import { restoredName } from './restored-name';

interface Listing {
  readonly items: readonly TrashEntry[];
  readonly cursor: string | null;
}

const START: Listing = { items: [], cursor: null };
/** Rows left below the rendered ones that make the next page worth asking for. */
const AHEAD = 10;
/** Refusals that say the list on screen is old. */
const STALE = ['not_in_trash', 'not_a_trash_root', 'node_not_found', 'purge_in_progress', 'parent_in_trash'];
const NO_NAMES: AuthorNames = { users: new Map(), devices: new Map(), tokens: new Map() };
const NO_ACTIONS: ReadonlySet<NodeAction> = new Set();

/** `/files/:nodeId/trash`: the trash roots of the Space of the folder (storage.md section 6.7). */
@Component({
  selector: 'app-trash-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, BytesPipe, DateTimePipe, Menu, NodeIcon, RouterLink, VirtualList, VirtualListItem],
  template: `
    @if (node(); as node) {
      <a class="dc-touch" [routerLink]="['/files', node.id]" i18n>Volver a la carpeta</a>
    }
    <h1 class="mt-2" tabindex="-1" i18n>Papelera</h1>
    <div class="min-h-6 mt-2 text-red-700 dark:text-red-300" role="alert">
      @if (error()) {
        <p data-testid="trash-error">{{ error() }}</p>
      }
    </div>
    @if (canEmpty()) {
      <button dcButton variant="secondary" type="button" data-testid="trash-empty" [disabled]="busy() || !online()" (click)="empty()" i18n>Vaciar papelera</button>
    }
    @if (listing().items.length > 0) {
      <dc-virtual-list
        class="mt-4"
        [label]="listLabel"
        [items]="listing().items"
        [more]="listing().cursor !== null"
        [key]="entryKey"
        [itemSize]="112"
        [maxHeight]="maxHeight"
        (rangeChange)="scrolled($event)"
      >
        <ng-template dcVirtualListItem let-entry let-index="index">
          <div data-testid="trash-row" class="flex h-full w-full items-center gap-2 border-b border-gray-200 px-1 dark:border-gray-800" [attr.data-index]="index" [attr.data-node]="entry.nodeId">
            <app-node-icon [kind]="entry.kind" />
            <div class="min-w-0 flex-1 text-sm">
              <p class="truncate text-base font-semibold">{{ entry.name }}</p>
              <p class="truncate" [title]="entry.originalPath">{{ entry.originalPath }}</p>
              <p class="dc-hint truncate" i18n>Enviado el {{ entry.trashedAt | dcDate }} por {{ author(entry) }}</p>
              <p class="dc-hint truncate">{{ entry.sizeBytes | dcBytes }} · <span i18n>Caduca el {{ entry.expiresAt | dcDate }}</span></p>
            </div>
            <dc-menu
              label="⋯"
              testId="trash-actions"
              [name]="menuLabel(entry)"
              [items]="menuOf(entry)"
              (opened)="loadPermissions(entry)"
              (selected)="run($event, entry)"
            />
          </div>
        </ng-template>
      </dc-virtual-list>
    } @else if (loaded()) {
      <p class="dc-hint mt-4" i18n>La papelera está vacía.</p>
    }
    @if (loading()) {
      <p class="dc-hint mt-2" i18n>Cargando…</p>
    }
    @if (failed()) {
      <button dcButton variant="secondary" type="button" class="mt-3" (click)="retry()" i18n>Reintentar</button>
    }
  `,
})
export class TrashPage {
  private readonly api = inject(TrashApi);
  private readonly nodes = inject(NodeApi);
  private readonly authors = inject(Authors);
  private readonly dialogs = inject(AppDialogs);
  private readonly spaces = inject(SpaceApi);
  private readonly announcer = inject(LiveAnnouncer);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly list = viewChild(VirtualList);
  protected readonly online = inject(ConnectivityService).online;

  protected readonly node = signal<NodeDetail | null>(null);
  protected readonly listing = signal<Listing>(START);
  /** The whole listing has been read at least once since the last reload. */
  protected readonly loaded = signal(false);
  protected readonly loading = signal(true);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  private readonly names = signal(NO_NAMES);
  private readonly admin = signal(false);
  private readonly permissions = signal<ReadonlyMap<string, ReadonlySet<NodeAction>>>(new Map());
  protected readonly canEmpty = computed(() => this.admin() && isSpaceRoot(this.node()) && this.listing().items.length > 0);
  protected readonly entryKey = (entry: TrashEntry) => entry.nodeId;
  protected readonly listLabel = $localize`Elementos de la papelera`;
  protected readonly maxHeight = Math.max(336, window.innerHeight - 280);
  private nodeId = '';
  private generation = 0;
  /** One per folder opened: a question about another one is not asked. */
  private visit = 0;
  /** Repeats the reading that failed. */
  private again: () => Promise<void> = () => this.reload();

  constructor() {
    // Gone: the same as being somewhere else.
    inject(DestroyRef).onDestroy(() => this.visit++);
    void this.authors.names().then((names) => this.names.set(names));
    inject(ActivatedRoute)
      .paramMap.pipe(takeUntilDestroyed())
      .subscribe((params) => void this.open(params.get('nodeId')!));
  }

  protected author(entry: TrashEntry): string {
    return authorLabel(entry.trashedBy, this.names());
  }

  protected menuLabel(entry: TrashEntry): string {
    return $localize`Acciones de ${entry.name}:name:`;
  }

  protected menuOf(entry: TrashEntry): MenuItem[] {
    const actions = this.permissions().get(entry.nodeId) ?? NO_ACTIONS;
    const disabled = (action: NodeAction) => !actions.has(action) || !this.online() || this.busy();
    return [
      { id: 'restore', label: $localize`Restaurar`, disabled: disabled('restore') },
      { id: 'purge', label: $localize`Eliminar definitivamente`, disabled: disabled('delete') },
    ];
  }

  /** Asked when the menu of an entry opens, never while listing. */
  protected async loadPermissions(entry: TrashEntry): Promise<void> {
    try {
      const { actions } = await firstValueFrom(this.nodes.myPermissions(entry.nodeId));
      this.permissions.update((all) => new Map(all).set(entry.nodeId, new Set(actions)));
    } catch {
      // Both actions stay disabled.
    }
  }

  protected run(action: string, entry: TrashEntry): void {
    if (action === 'restore') void this.restore(entry);
    else if (action === 'purge') void this.purge(entry);
  }

  protected scrolled(range: ListRange): void {
    if (range.end >= this.listing().items.length - AHEAD && this.listing().cursor !== null && !this.loading()) {
      void this.fill(this.listing(), this.listing().items.length + 1);
    }
  }

  protected retry(): void {
    if (this.node()) void this.again();
    else void this.open(this.nodeId);
  }

  private async open(nodeId: string): Promise<void> {
    const generation = ++this.generation;
    this.visit++;
    this.nodeId = nodeId;
    this.node.set(null);
    this.listing.set(START);
    this.admin.set(false);
    this.permissions.set(new Map());
    this.loaded.set(false);
    this.loading.set(true);
    this.failed.set(false);
    this.error.set('');
    void firstValueFrom(this.nodes.myPermissions(nodeId)).then(
      ({ actions }) => {
        if (nodeId === this.nodeId) this.admin.set(actions.includes('admin'));
      },
      () => undefined,
    );
    try {
      const node = await firstValueFrom(this.nodes.get(nodeId));
      if (generation !== this.generation) return;
      this.node.set(node);
      await this.fill(START, 1);
    } catch (error) {
      if (generation === this.generation) this.fail(error);
    }
  }

  /** Reads from the beginning at least as much as is on screen, without emptying it meanwhile. */
  private reload(): Promise<void> {
    return this.fill(START, Math.max(1, this.listing().items.length));
  }

  /**
   * Asks for pages after `from` until there are `wanted` entries or no cursor: a page may be empty and still have one.
   */
  private async fill(from: Listing, wanted: number, retried = false): Promise<void> {
    const node = this.node();
    if (!node) return;
    const generation = ++this.generation;
    this.loading.set(true);
    this.failed.set(false);
    let { items, cursor } = from;
    try {
      do {
        const page = await firstValueFrom(this.api.list(node.spaceId, cursor));
        if (generation !== this.generation) return;
        items = [...items, ...page.items];
        cursor = page.nextCursor;
        // Reading again, the rows of the later pages stay until their pages have been read.
        if (cursor === null || (items.length > 0 && items.length >= this.listing().items.length)) this.listing.set({ items, cursor });
      } while (cursor !== null && items.length < wanted);
      this.loaded.set(cursor === null);
      this.loading.set(false);
    } catch (error) {
      if (generation !== this.generation) return;
      if (!retried && cursor !== null && toApiError(error).code === 'invalid_cursor') await this.fill(START, wanted, true);
      else {
        // A next page is asked from what is on screen then; a reading from the beginning, from the beginning.
        this.again = from === START ? () => this.fill(START, wanted) : () => this.fill(this.listing(), this.listing().items.length + 1);
        this.fail(error);
      }
    }
  }

  private fail(error: unknown): void {
    this.loading.set(false);
    this.failed.set(true);
    this.error.set(describeError(toApiError(error)).text);
  }

  private async restore(entry: TrashEntry): Promise<void> {
    if (this.busy()) return;
    const index = this.indexOf(entry);
    const stillThere = this.stillThere();
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(this.api.restore(entry.nodeId));
    } catch (error) {
      const apiError = toApiError(error);
      this.busy.set(false);
      // The name is only asked for on the screen where the restore was asked.
      if (apiError.code === 'name_conflict' && stillThere()) await this.restoreAs(entry, index);
      else await this.refused(entry, error, index);
      return;
    }
    await this.done($localize`«${entry.name}:name:» restaurado`, entry, index);
  }

  /** Another element took the name: asks for one, for as long as it keeps clashing. */
  private async restoreAs(entry: TrashEntry, index: number): Promise<void> {
    let refusal: unknown;
    const data: NameDialogData = {
      title: $localize`Ya existe «${entry.name}:name:»: elige otro nombre`,
      confirmLabel: $localize`Restaurar`,
      initial: restoredName(entry.name, entry.kind),
      save: async (name) => {
        try {
          await firstValueFrom(this.api.restore(entry.nodeId, name));
          return null;
        } catch (error) {
          const apiError = toApiError(error);
          if (apiError.code === 'name_conflict' || apiError.code === 'invalid_name') return describeError(apiError).text;
          // Not about the name: the dialog closes and the page explains it.
          refusal = error;
          return null;
        }
      },
    };
    const saved = await this.dialogs.open<boolean, NameDialogData>(NameDialog, { data, labelledBy: 'name-dialog-title' });
    if (refusal !== undefined) await this.refused(entry, refusal, index);
    else if (saved) await this.done($localize`«${entry.name}:name:» restaurado`, entry, index);
  }

  private async purge(entry: TrashEntry): Promise<void> {
    const confirmed = await this.dialogs.confirm({
      title: $localize`Eliminar definitivamente`,
      message: $localize`«${entry.name}:name:» y todas sus Versiones se borrarán para siempre. No se puede deshacer.`,
      confirmLabel: $localize`Eliminar definitivamente`,
    });
    if (!confirmed || this.busy()) return;
    const index = this.indexOf(entry);
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(this.api.purge(entry.nodeId));
    } catch (error) {
      this.busy.set(false);
      await this.refused(entry, error, index);
      return;
    }
    await this.done($localize`«${entry.name}:name:» eliminado definitivamente`, entry, index);
  }

  protected async empty(): Promise<void> {
    const node = this.node();
    if (!node || this.busy()) return;
    const stillThere = this.stillThere();
    this.busy.set(true);
    this.error.set('');
    try {
      const count = await this.countRoots(node.spaceId);
      if (!stillThere()) return;
      if (count > 0) {
        const space = await this.spaceName(node);
        // Counting takes a request per page: by now the user may be looking at another Space.
        if (!stillThere()) return;
        const confirmed = await this.dialogs.confirm({
          title: $localize`Vaciar papelera`,
          message:
            count === 1
              ? $localize`Se eliminará definitivamente 1 elemento del Espacio «${space}:space:», con sus Versiones. No se puede deshacer.`
              : $localize`Se eliminarán definitivamente ${count}:count: elementos del Espacio «${space}:space:», con sus Versiones. No se puede deshacer.`,
          confirmLabel: $localize`Vaciar papelera`,
        });
        if (!confirmed || !stillThere()) return;
        const { purgedRoots } = await firstValueFrom(this.api.empty(node.spaceId));
        void this.announcer.announce($localize`Papelera vaciada. Elementos eliminados: ${purgedRoots}:count:`);
      }
      await this.reload();
      this.focusRow(0);
    } catch (error) {
      if (!stillThere()) return;
      this.error.set(describeError(toApiError(error)).text);
      await this.reload();
    } finally {
      this.busy.set(false);
    }
  }

  /** Whether the folder on screen now is still on screen later. */
  private stillThere(): () => boolean {
    const visit = this.visit;
    return () => visit === this.visit;
  }

  /** The name the Space has now; the one of its root folder if the list cannot be read. */
  private async spaceName(root: NodeDetail): Promise<string> {
    try {
      const spaces = await firstValueFrom(this.spaces.list());
      return spaces.find((space) => space.id === root.spaceId)?.name ?? root.name;
    } catch {
      return root.name;
    }
  }

  /** The API gives no total: all the pages are read (again from the start, once, if a cursor expires). */
  private async countRoots(spaceId: string, retried = false): Promise<number> {
    let count = 0;
    let cursor: string | null = null;
    try {
      do {
        const page: { items: readonly TrashEntry[]; nextCursor: string | null } = await firstValueFrom(this.api.list(spaceId, cursor));
        count += page.items.length;
        cursor = page.nextCursor;
      } while (cursor !== null);
    } catch (error) {
      if (!retried && cursor !== null && toApiError(error).code === 'invalid_cursor') return this.countRoots(spaceId, true);
      throw error;
    }
    return count;
  }

  /** After a change: reads again and leaves the focus where the entry was. */
  private async done(message: string, entry: TrashEntry, index: number): Promise<void> {
    this.busy.set(false);
    void this.announcer.announce(message);
    await this.reload();
    this.focusRow(index, entry.nodeId);
  }

  private async refused(entry: TrashEntry, error: unknown, index: number): Promise<void> {
    const apiError = toApiError(error);
    const parent = apiError.code === 'parent_in_trash' ? this.trashedAncestor(entry) : undefined;
    this.error.set(
      parent
        ? $localize`«${parent.name}:name:» está en la papelera. Restáurala primero`
        : describeError(apiError).text,
    );
    if (!STALE.includes(apiError.code ?? '')) return;
    await this.reload();
    this.focusRow(index, entry.nodeId);
  }

  /** The loaded root that held the entry, when its path says so (hidden folders come as `…`). */
  private trashedAncestor(entry: TrashEntry): TrashEntry | undefined {
    return this.listing().items.find(
      (other) => other.nodeId !== entry.nodeId && entry.originalPath.startsWith(`${other.originalPath}/`),
    );
  }

  private indexOf(entry: TrashEntry): number {
    return this.listing().items.findIndex((other) => other.nodeId === entry.nodeId);
  }

  /**
   * The focus goes to the row at `index`, unless the user has put it elsewhere meanwhile: it is still free, on the
   * entry that was acted on (`from`) or, without one, on «Vaciar papelera».
   */
  private focusRow(index: number, from?: string): void {
    afterNextRender(
      () => {
        if (!this.focusIsFree(from)) return;
        const target = Math.max(0, Math.min(index, this.listing().items.length - 1));
        const button = () => this.host.nativeElement.querySelector<HTMLElement>(`[data-index="${target}"] [data-testid="trash-actions"]`);
        if (this.listing().items.length === 0) return this.host.nativeElement.querySelector('h1')?.focus();
        const rendered = button();
        if (rendered) return rendered.focus();
        // Further down than what is rendered: bring it into view first.
        this.list()?.scrollTo(target);
        afterNextRender(() => button()?.focus(), { injector: this.injector });
      },
      { injector: this.injector },
    );
  }

  private focusIsFree(from: string | undefined): boolean {
    const { activeElement, body } = this.host.nativeElement.ownerDocument;
    if (this.host.nativeElement.ownerDocument.querySelector('[role="menu"], [role="dialog"], [role="alertdialog"]')) return false;
    if (!activeElement || activeElement === body) return true;
    if (from === undefined) return activeElement === this.host.nativeElement.querySelector('[data-testid="trash-empty"]');
    return this.host.nativeElement.contains(activeElement) && activeElement.closest('[data-node]')?.getAttribute('data-node') === from;
  }
}
