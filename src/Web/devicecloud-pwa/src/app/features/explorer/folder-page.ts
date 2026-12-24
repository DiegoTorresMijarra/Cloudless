import { ListRange } from '@angular/cdk/collections';
import { CdkDrag, CdkDragEnd, CdkDragStart, CdkDropList } from '@angular/cdk/drag-drop';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  afterEveryRender,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { NodeAction, NodeApi, NodeChild } from '../../shared/api/node-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Breadcrumbs } from '../../shared/ui/breadcrumbs';
import { selectionOfDrop, selectionOfFiles } from '../../core/upload/dropped-items';
import { UploadIntake } from '../../core/upload/upload-intake';
import { UploadQueue } from '../../core/upload/upload-queue';
import { Button } from '../../shared/ui/button';
import { BytesPipe, DateTimePipe } from '../../shared/ui/format';
import { Menu } from '../../shared/ui/menu';
import { VirtualList, VirtualListItem } from '../../shared/ui/virtual-list';
import { crumbs, isSpaceRoot } from './crumbs';
import { Downloads } from './downloads';
import { FolderStore } from './folder-store';
import { itemMenu } from './item-menu';
import { NodeIcon } from './node-icon';
import { NodeOperations, SourceFolder } from './node-operations';
import type { PreviewData } from './preview-panel';
import { SearchBox } from './search-box';
import { Thumbnails } from './thumbnails';
import type { SharePanelData } from './share-panel';
import type { VersioningPanelData } from './versioning-panel';
import type { VersionsData } from './versions-panel';

type SortBy = 'name' | 'size' | 'date';

/** Rows left below the rendered ones that make the next page worth asking for. */
const AHEAD = 10;
const LONG_PRESS_MS = 500;
const TRAIL_KEY = 'dc.explorer.trail';
const NO_ACTIONS: ReadonlySet<NodeAction> = new Set();

/**
 * `/files/:nodeId`: the content of a folder (or the data of a file). The preview opens over it; the panels of
 * later issues (Versiones, sharing) go next to the list in this page.
 */
@Component({
  selector: 'app-folder-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Breadcrumbs, Button, BytesPipe, CdkDrag, CdkDropList, DateTimePipe, Menu, NodeIcon, RouterLink, SearchBox, VirtualList, VirtualListItem],
  providers: [FolderStore, Thumbnails],
  template: `
    @if (store.node(); as node) {
      <div class="flex flex-wrap items-center gap-x-3">
        <a data-testid="up" class="dc-touch" [routerLink]="upLink()" i18n>Subir un nivel</a>
        <dc-breadcrumbs [items]="trail()" />
      </div>
      <div class="mt-2 flex flex-wrap items-center justify-between gap-x-3">
        <h1 class="min-w-0 break-words">{{ node.name }}</h1>
        @if (isSpaceRoot(node)) {
          <!-- On the heading line: the list, and the menus of its rows, stay where they are. -->
          <a class="dc-touch -my-2" data-testid="trash-link" [routerLink]="['/files', node.id, 'trash']" i18n>Papelera</a>
        }
      </div>

      @if (node.kind === 'file') {
        <dl class="dc-card mt-4 grid grid-cols-[auto_1fr] gap-x-4 gap-y-2">
          @if (node.current; as current) {
            <dt i18n>Tamaño</dt>
            <dd>{{ current.size | dcBytes }}</dd>
            <dt i18n>Subido</dt>
            <dd>{{ current.uploadedAt | dcDate }}</dd>
          }
        </dl>
        @if (node.current && can('read')) {
          <div class="mt-3 flex flex-wrap gap-3">
            <button dcButton type="button" [disabled]="!online()" (click)="preview(node)" i18n>Vista previa</button>
            <button dcButton variant="secondary" type="button" [disabled]="!online()" (click)="download(node.id)" i18n>Descargar</button>
          </div>
        }
        @if (can('history')) {
          <button dcButton variant="secondary" type="button" class="mt-3" data-testid="file-versions" [disabled]="!online()" (click)="versions(node)" i18n>Versiones</button>
        }
        @if (can('share') || can('admin')) {
          <button dcButton variant="secondary" type="button" class="mt-3 ml-3" [disabled]="!online()" (click)="share(node)" i18n>Compartir</button>
        }
      } @else {
        <!-- Files of the system only: dragging Nodes inside the list is the CDK, which uses pointer events. -->
        <div
          data-testid="drop-zone"
          class="mt-1 min-h-64 rounded-md outline-offset-4"
          [class.outline-2]="dropping()"
          [class.outline-dashed]="dropping()"
          [class.outline-blue-600]="dropping()"
          (dragenter)="filesOver($event)"
          (dragover)="filesOver($event)"
          (dragleave)="filesLeft($event)"
          (drop)="filesDropped($event)"
        >
        <p role="status">
          @if (dropping()) {
            <span i18n>Suelta para subir a esta carpeta</span>
          }
        </p>
        <app-search-box class="mt-3 block" (term)="search($event)" />
        <div class="mt-3 flex flex-wrap gap-3">
          @if (can('write')) {
            <button dcButton type="button" [disabled]="!online()" (click)="createFolder()" i18n>Nueva carpeta</button>
            <button dcButton type="button" [disabled]="!online()" (click)="files.click()" i18n>Subir ficheros</button>
            <input #files type="file" multiple hidden data-testid="upload-input" (change)="upload(files)" />
            <button dcButton type="button" [disabled]="!online()" (click)="folder.click()" i18n>Subir carpeta</button>
            <input #folder type="file" webkitdirectory hidden data-testid="upload-folder-input" (change)="upload(folder)" />
          }
          @if (can('read')) {
            <button dcButton variant="secondary" type="button" [disabled]="!online()" (click)="downloadZip(node.id)" i18n>Descargar como ZIP</button>
          }
          @if (can('share') || can('admin')) {
            <button dcButton variant="secondary" type="button" [disabled]="!online()" (click)="share(node)" i18n>Compartir</button>
          }
          <!-- Not on the root of a Space: an own policy there would override the one of Administración. -->
          @if (can('admin') && !isSpaceRoot(node)) {
            <button dcButton variant="secondary" type="button" [disabled]="!online()" (click)="versioning(node)" i18n>Política de versionado</button>
          }
        </div>
        <div class="mt-4 flex flex-wrap items-center gap-2">
          <span id="sort-label" i18n>Ordenar por</span>
          <div class="flex gap-1" role="group" aria-labelledby="sort-label">
            <button dcButton variant="secondary" type="button" data-testid="sort-name" [attr.aria-pressed]="sortBy() === 'name'" (click)="sortBy.set('name')" i18n>Nombre</button>
            <button dcButton variant="secondary" type="button" data-testid="sort-size" [attr.aria-pressed]="sortBy() === 'size'" (click)="sortBy.set('size')" i18n>Tamaño</button>
            <button dcButton variant="secondary" type="button" data-testid="sort-date" [attr.aria-pressed]="sortBy() === 'date'" (click)="sortBy.set('date')" i18n>Fecha</button>
          </div>
          @if (sortBy() !== 'name' && !store.complete()) {
            <span class="dc-hint" i18n>Solo se ordena lo ya cargado.</span>
          }
        </div>

        <div data-testid="selection" class="mt-2 flex min-h-11 flex-wrap items-center gap-3" aria-live="polite">
          @if (selected().size > 0) {
            <span i18n>{selected().size, plural, =1 {1 seleccionado} other {{{ selected().size }} seleccionados}}</span>
            <button dcButton variant="secondary" type="button" (click)="clearSelection()" i18n>Quitar selección</button>
            @if (can('move')) {
              <button dcButton variant="secondary" type="button" [disabled]="!online()" (click)="moveSelected()" i18n>Mover a…</button>
            }
            @if (can('delete')) {
              <button dcButton variant="secondary" type="button" [disabled]="!online()" (click)="trashSelected()" i18n>Enviar a la papelera</button>
            }
          }
        </div>

        @if (items().length > 0) {
          <div cdkDropList [cdkDropListSortingDisabled]="true">
          <dc-virtual-list
            [label]="listLabel"
            [items]="items()"
            [key]="itemKey"
            [keep]="drag()?.item?.id ?? null"
            [more]="!store.complete()"
            [itemSize]="56"
            [maxHeight]="maxHeight"
            (rangeChange)="range.set($event)"
          >
            <ng-template dcVirtualListItem let-item let-index="index">
              <div
                data-testid="node-row"
                class="flex h-full w-full items-center gap-2 border-b border-gray-200 px-1 select-none dark:border-gray-800"
                [class.bg-blue-50]="selected().has(item.id)"
                [class.dark:bg-blue-950]="selected().has(item.id)"
                [attr.data-index]="index"
                [attr.data-drop-id]="item.kind === 'file' ? null : item.id"
                cdkDrag
                [cdkDragDisabled]="!can('move') || !online()"
                [cdkDragStartDelay]="dragDelay"
                (cdkDragStarted)="dragStarted($event, item)"
                (cdkDragEnded)="dragEnded($event)"
                (keydown)="onKey($event, index)"
                (pointerdown)="pressStart($event, item)"
                (pointermove)="pressMove($event)"
                (pointerup)="pressEnd()"
                (pointercancel)="pressEnd()"
                (pointerleave)="pressEnd()"
                (contextmenu)="pressed && $event.preventDefault()"
              >
                <label class="dc-touch shrink-0">
                  <input
                    type="checkbox"
                    class="size-5"
                    [checked]="selected().has(item.id)"
                    [attr.aria-label]="selectLabel(item)"
                    (change)="toggle(item)"
                  />
                </label>
                @if (thumbnailOf(item); as url) {
                  <img crossorigin="anonymous" class="size-10 shrink-0 rounded object-cover" alt="" [src]="url" />
                } @else {
                  <app-node-icon [kind]="item.kind" />
                }
                <a data-testid="node-name" class="flex min-h-11 min-w-0 flex-1 items-center" [routerLink]="['/files', item.id]">
                  <span class="truncate">{{ item.name }}</span>
                </a>
                <span class="hidden w-24 shrink-0 text-end text-sm sm:block">
                  @if (item.current) {
                    {{ item.current.size | dcBytes }}
                  }
                </span>
                <span class="hidden w-44 shrink-0 text-end text-sm md:block">{{ dateOf(item) | dcDate }}</span>
                <dc-menu
                  label="⋯"
                  [name]="menuLabel(item)"
                  [items]="menuOf(item)"
                  (opened)="loadPermissions(item)"
                  (selected)="run($event, item)"
                />
              </div>
            </ng-template>
          </dc-virtual-list>
          </div>
        } @else if (store.complete()) {
          <p class="dc-hint mt-4" i18n>Esta carpeta está vacía.</p>
        }
        @if (store.loading()) {
          <p class="dc-hint mt-2" i18n>Cargando…</p>
        }
        </div>
      }
    } @else if (store.loading()) {
      <p class="dc-hint" i18n>Cargando…</p>
    }
    @if (store.failed()) {
      <button dcButton variant="secondary" type="button" class="mt-3" (click)="retry()" i18n>Reintentar</button>
    }
  `,
})
export class FolderPage {
  protected readonly isSpaceRoot = isSpaceRoot;
  protected readonly store = inject(FolderStore);
  private readonly thumbnails = inject(Thumbnails);
  private readonly api = inject(NodeApi);
  private readonly router = inject(Router);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly operations = inject(NodeOperations);
  private readonly downloads = inject(Downloads);
  private readonly dialogs = inject(AppDialogs);
  private readonly injector = inject(Injector);
  private readonly list = viewChild(VirtualList);
  /** The element a search result points at (`?selected=`), until it is found. */
  private readonly wanted = signal<string | null>(null);
  protected readonly online = inject(ConnectivityService).online;
  /** A touch drags after the long press that selects, so that neither scrolling nor selecting start one. */
  protected readonly dragDelay = { touch: 700, mouse: 0 };

  private nodeId = '';
  private destroyed = false;
  private readonly uploads = inject(UploadQueue);
  private readonly intake = inject(UploadIntake);
  protected readonly dropping = signal(false);
  protected readonly itemKey = (item: NodeChild) => item.id;
  protected readonly listLabel = $localize`Contenido de la carpeta`;
  protected readonly maxHeight = Math.max(280, window.innerHeight - 320);
  protected readonly range = signal<ListRange>({ start: 0, end: 0 });
  protected readonly sortBy = signal<SortBy>('name');
  protected readonly selected = signal<ReadonlySet<string>>(new Set());
  private readonly permissions = signal<ReadonlyMap<string, ReadonlySet<NodeAction>>>(new Map());
  /** The element a selection extended with Shift started at. */
  private anchor = '';
  /** The drag going on: what is dragged, its row, and what the list showed when it started. */
  protected readonly drag = signal<{ item: NodeChild; row: CdkDrag; shown: readonly NodeChild[] } | null>(null);

  protected pressed = false;
  private longPressed = false;
  private pressTimer: ReturnType<typeof setTimeout> | undefined;
  private pressOrigin = { x: 0, y: 0 };

  /** The loaded children in the order on screen: the server sorts by name, the other orders only move these. */
  protected readonly items = computed(() => this.drag()?.shown ?? this.ordered());
  private readonly ordered = computed(() => {
    const items = this.store.items();
    const by = this.sortBy();
    if (by === 'name') return items;
    const key = (item: NodeChild) => (by === 'size' ? (item.current?.size ?? -1) : Date.parse(this.dateOf(item)));
    return [...items].sort((a, b) => key(b) - key(a));
  });
  protected readonly trail = computed(() =>
    crumbs(this.store.node()?.path ?? []).map((crumb) =>
      crumb.link ? { ...crumb, dropId: crumb.link[1] as string } : crumb,
    ),
  );
  protected readonly upLink = computed<readonly string[]>(() => {
    const node = this.store.node();
    if (node?.parentId) return ['/files', node.parentId];
    // Hidden ancestors: the way in was «Compartido conmigo». Otherwise this is the root of an Espacio.
    return node && !isSpaceRoot(node) ? ['/shared'] : ['/files'];
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.destroyed = true));
    afterEveryRender(() => this.dropLostDrag());
    // Capture phase: the click that follows a long press must stop before `routerLink` or the checkbox see it,
    // and so must the click on the name of a file, which opens the preview.
    this.host.nativeElement.addEventListener('click', (event) => this.onClick(event), true);
    // A long press may end without a `click`: the next gesture or key must not pay for it.
    for (const start of ['pointerdown', 'keydown']) {
      this.host.nativeElement.addEventListener(start, () => (this.longPressed = false), true);
    }
    const route = inject(ActivatedRoute);
    this.uploads.completed.pipe(takeUntilDestroyed()).subscribe((parentId) => {
      if (parentId === this.nodeId) void this.store.refreshSoon();
    });
    route.paramMap.pipe(takeUntilDestroyed()).subscribe((params) => this.show(params.get('nodeId')!));
    route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((params) => this.wanted.set(params.get('selected')));
    effect(() => this.selectWanted());
    effect(() => {
      // What is no longer in the folder is no longer selected.
      const items = this.store.items();
      if (!this.store.loading() && !this.store.failed()) untracked(() => this.keepSelected(items));
    });

    effect(() => {
      const { store } = this;
      const near = this.range().end >= this.items().length - AHEAD;
      if (near && store.node() && !store.complete() && !store.loading() && !store.failed()) {
        untracked(() => void store.loadMore());
      }
    });
    effect(() => {
      const { start, end } = this.range();
      const visible = this.items().slice(start, end);
      untracked(() => this.thumbnails.want(visible));
    });
    effect(() => {
      const node = this.store.node();
      if (node) remember(node.id, node.path.slice(0, -1).flatMap((s) => (s.hidden ? [] : [s.id])));
    });
    effect(() => {
      if (this.store.missing()) untracked(() => this.goBack());
    });
  }

  /** End of a drag: moves to the folder (row or crumb) under the pointer. */
  async drop(dragged: NodeChild, point: { x: number; y: number }): Promise<void> {
    const node = this.store.node();
    if (!node || !this.online()) return;
    const items = this.selected().has(dragged.id)
      ? this.items().filter((item) => this.selected().has(item.id))
      : this.items().filter((item) => item.id === dragged.id);
    // The preview that follows the pointer is a copy of the dragged row, so its own ids never count.
    const id = this.host.nativeElement.ownerDocument
      .elementsFromPoint(point.x, point.y)
      .map((element) => element.closest('[data-drop-id]')?.getAttribute('data-drop-id'))
      .find((id) => id && !items.some((item) => item.id === id));
    const name =
      this.items().find((item) => item.id === id)?.name ??
      node.path.flatMap((s) => (!s.hidden && s.id === id ? [s.name] : []))[0];
    if (!items.length || !id || id === node.id || name === undefined) return;
    await this.change(() => this.operations.move(items, this.source(), { nodeId: id, name, spaceId: node.spaceId }));
  }

  protected can(action: NodeAction): boolean {
    return this.store.actions().has(action);
  }

  protected search(term: string): void {
    if (term) void this.router.navigate(['/files', this.nodeId, 'search'], { queryParams: { q: term } });
  }

  protected download(nodeId: string): void {
    void this.downloads.file(nodeId);
  }

  protected downloadZip(nodeId: string): void {
    void this.downloads.zip(nodeId);
  }

  /** Over the list; loaded when first used. */
  protected async preview(item: NodeChild): Promise<void> {
    const files = item.id === this.nodeId ? [item] : this.items();
    const data: PreviewData = {
      id: item.id,
      items: files.flatMap(({ id, name, current }) => (current ? [{ id, name, versionId: current.versionId }] : [])),
    };
    const { PreviewPanel } = await import('./preview-panel');
    await this.dialogs.open(PreviewPanel, { data, labelledBy: 'preview-title' });
  }

  /** Over the list; loaded when first used. */
  protected async share(item: Pick<NodeChild, 'id' | 'name' | 'kind'>): Promise<void> {
    const current = item.id === this.nodeId;
    const data: SharePanelData = {
      nodeId: item.id,
      name: item.name,
      isFolder: item.kind !== 'file',
      isRoot: current && isSpaceRoot(this.store.node()),
      actions: current ? this.store.actions() : (this.permissions().get(item.id) ?? NO_ACTIONS),
    };
    const { SharePanel } = await import('./share-panel');
    await this.dialogs.open(SharePanel, { data, labelledBy: 'share-title' });
  }

  protected async versioning(item: Pick<NodeChild, 'id' | 'name'>): Promise<void> {
    const path = this.store.node()?.path ?? [];
    const data: VersioningPanelData = {
      nodeId: item.id,
      name: item.name,
      path: item.id === this.nodeId ? path : [...path, { id: item.id, name: item.name }],
    };
    const { VersioningPanel } = await import('./versioning-panel');
    await this.dialogs.open(VersioningPanel, { data, labelledBy: 'versioning-title' });
  }

  /** Over the list; loaded when first used. */
  protected async versions(item: Pick<NodeChild, 'id' | 'name'>): Promise<void> {
    const nodeId = this.nodeId;
    const actions = item.id === nodeId ? this.store.actions() : (this.permissions().get(item.id) ?? NO_ACTIONS);
    let changed = false;
    const data: VersionsData = {
      nodeId: item.id,
      name: item.name,
      actions: [...actions],
      changed: () => {
        changed = true;
        if (nodeId === this.nodeId) void this.store.refresh();
      },
    };
    const { VersionsPanel } = await import('./versions-panel');
    await this.dialogs.open(VersionsPanel, { data, labelledBy: 'versions-title' });
    if (changed && item.id !== nodeId) this.refocusMenu(item);
  }

  /** The refresh may have drawn the row again, leaving the dialog nothing to give the focus back to. */
  private refocusMenu(item: Pick<NodeChild, 'id' | 'name'>): void {
    afterNextRender(
      () => {
        const document = this.host.nativeElement.ownerDocument;
        if (document.activeElement && document.activeElement !== document.body) return;
        const label = this.menuLabel(item);
        [...this.host.nativeElement.querySelectorAll<HTMLElement>('[data-testid="node-row"] dc-menu button')]
          .find((button) => button.getAttribute('aria-label') === label)
          ?.focus();
      },
      { injector: this.injector },
    );
  }

  protected upload(input: HTMLInputElement): void {
    void this.intake.add(this.nodeId, selectionOfFiles([...(input.files ?? [])]));
    // So choosing the same file again is a change.
    input.value = '';
  }

  protected filesOver(event: DragEvent): void {
    if (!this.takesFiles(event)) return;
    event.preventDefault();
    event.dataTransfer!.dropEffect = 'copy';
    this.dropping.set(true);
  }

  protected filesLeft(event: DragEvent): void {
    const zone = event.currentTarget as HTMLElement;
    if (!zone.contains(event.relatedTarget as Node | null)) this.dropping.set(false);
  }

  protected filesDropped(event: DragEvent): void {
    this.dropping.set(false);
    if (!this.takesFiles(event)) return;
    event.preventDefault();
    const nodeId = this.nodeId;
    // Read now: the DataTransfer is empty once this handler returns.
    void selectionOfDrop(event.dataTransfer!).then((selection) => this.intake.add(nodeId, selection));
  }

  private takesFiles(event: DragEvent): boolean {
    return !!event.dataTransfer?.types.includes('Files') && this.can('write') && this.online();
  }

  protected createFolder(): void {
    void this.change(() => this.operations.createFolder(this.nodeId));
  }

  protected moveSelected(): void {
    const items = this.selectedItems();
    void this.change(() => this.operations.moveWithPicker(items, this.source(), this.stillHere()));
  }

  protected trashSelected(): void {
    const items = this.selectedItems();
    void this.change(() => this.operations.trash(items));
  }

  /** The list stays as it is for as long as the drag lasts: the CDK holds the row and the place it left. */
  protected dragStarted(event: CdkDragStart, item: NodeChild): void {
    this.drag.set({ item, row: event.source, shown: this.items() });
    this.pressEnd();
    this.longPressed = true;
  }

  protected dragEnded(event: CdkDragEnd): void {
    event.source.reset();
    this.releaseClick();
    const drag = this.drag();
    if (!drag) return;
    // Unless another drag started meanwhile.
    const unfreeze = () => this.drag() === drag && this.drag.set(null);
    if (!this.store.items().some((other) => other.id === drag.item.id)) unfreeze();
    // The drop reads the rows on screen: the list moves again after it.
    else void this.drop(drag.item, event.dropPoint).finally(unfreeze);
  }

  /** A row destroyed while it is dragged ends the drag without the CDK saying so. */
  private dropLostDrag(): void {
    const drag = this.drag();
    if (!drag || drag.row.element.nativeElement.isConnected) return;
    this.drag.set(null);
    this.releaseClick();
  }

  /** The click that may follow the release comes before any timer. */
  private releaseClick(): void {
    setTimeout(() => (this.longPressed = false));
  }

  private selectedItems(): NodeChild[] {
    return this.items().filter((item) => this.selected().has(item.id));
  }

  private source(): SourceFolder {
    return { folderId: this.nodeId, spaceId: this.store.node()!.spaceId };
  }

  /** Whether the folder on screen now is still on screen later. */
  private stillHere(): () => boolean {
    const nodeId = this.nodeId;
    return () => nodeId === this.nodeId && !this.destroyed;
  }

  /** Runs a change and, if it asks for it and the folder is still on screen, reloads it. */
  private async change(operation: () => Promise<boolean>): Promise<void> {
    const nodeId = this.nodeId;
    if (!(await operation()) || nodeId !== this.nodeId) return;
    this.clearSelection();
    await this.store.refresh();
  }

  protected retry(): void {
    if (this.store.node()) void this.store.retry();
    else void this.store.open(this.nodeId);
  }

  protected thumbnailOf(item: NodeChild): string | undefined {
    return item.current ? this.thumbnails.urls().get(item.current.versionId) : undefined;
  }

  protected dateOf(item: NodeChild): string {
    return item.current?.uploadedAt ?? item.updatedAt;
  }

  protected selectLabel(item: NodeChild): string {
    return $localize`Seleccionar ${item.name}:name:`;
  }

  protected menuLabel(item: Pick<NodeChild, 'name'>): string {
    return $localize`Acciones de ${item.name}:name:`;
  }

  protected menuOf(item: NodeChild) {
    return itemMenu(item, this.permissions().get(item.id) ?? NO_ACTIONS, this.online());
  }

  /** Asked when the menu of an item opens, never while listing. */
  protected async loadPermissions(item: NodeChild): Promise<void> {
    const nodeId = this.nodeId;
    try {
      const { actions } = await firstValueFrom(this.api.myPermissions(item.id));
      if (nodeId === this.nodeId) this.permissions.update((all) => new Map(all).set(item.id, new Set(actions)));
    } catch {
      // The menu keeps only what needs no permission.
    }
  }

  protected run(action: string, item: NodeChild): void {
    if (action === 'open') void this.router.navigate(['/files', item.id]);
    else if (action === 'preview') void this.preview(item);
    else if (action === 'download') this.download(item.id);
    else if (action === 'zip') this.downloadZip(item.id);
    else if (action === 'versions') void this.versions(item);
    else if (action === 'share') void this.share(item);
    else if (action === 'versioning') void this.versioning(item);
    else if (action === 'rename') void this.change(() => this.operations.rename(item));
    else if (action === 'move') void this.change(() => this.operations.moveWithPicker([item], this.source(), this.stillHere()));
    else if (action === 'trash') void this.change(() => this.operations.trash([item]));
  }

  protected toggle(item: NodeChild): void {
    this.anchor = item.id;
    this.selected.update((selected) => {
      const next = new Set(selected);
      if (!next.delete(item.id)) next.add(item.id);
      return next;
    });
  }

  protected clearSelection(): void {
    this.selected.set(new Set());
  }

  /** Arrows move between rows (with Shift they extend the selection), Ctrl+A selects what is loaded, Escape nothing. */
  protected onKey(event: KeyboardEvent, index: number): void {
    const items = this.items();
    if (event.key === 'Escape') return this.clearSelection();
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'a') {
      event.preventDefault();
      return this.selected.set(new Set(items.map((i) => i.id)));
    }
    const step = event.key === 'ArrowDown' ? 1 : event.key === 'ArrowUp' ? -1 : 0;
    const target = index + step;
    if (step === 0 || target < 0 || target >= items.length) return;
    const control = (event.target as HTMLElement).matches('input') ? 'input' : '[data-testid="node-name"]';
    const next = this.host.nativeElement.querySelector<HTMLElement>(`[data-index="${target}"] ${control}`);
    if (!next) return;
    event.preventDefault();
    if (event.shiftKey) {
      if (this.selected().size === 0 || !items.some((i) => i.id === this.anchor)) this.anchor = items[index].id;
      const anchor = items.findIndex((i) => i.id === this.anchor);
      const [from, to] = [Math.min(anchor, target), Math.max(anchor, target)];
      this.selected.set(new Set(items.slice(from, to + 1).map((i) => i.id)));
    }
    next.focus();
  }

  protected pressStart(event: PointerEvent, item: NodeChild): void {
    this.longPressed = false;
    if (event.pointerType === 'mouse') return;
    this.pressed = true;
    this.pressOrigin = { x: event.clientX, y: event.clientY };
    clearTimeout(this.pressTimer);
    this.pressTimer = setTimeout(() => {
      this.longPressed = true;
      this.toggle(item);
    }, LONG_PRESS_MS);
  }

  protected pressMove(event: PointerEvent): void {
    if (this.pressed && Math.hypot(event.clientX - this.pressOrigin.x, event.clientY - this.pressOrigin.y) > 10) this.pressEnd();
  }

  protected pressEnd(): void {
    this.pressed = false;
    clearTimeout(this.pressTimer);
  }

  private onClick(event: MouseEvent): void {
    const file = this.longPressed ? undefined : this.fileClicked(event);
    if (!this.longPressed && !file) return;
    this.longPressed = false;
    event.preventDefault();
    event.stopPropagation();
    if (!file) return;
    // The dialog gives the focus back to what had it, and not every browser focuses a link on click.
    (event.target as Element).closest('a')?.focus();
    void this.preview(file);
  }

  /** The file whose name got a plain click; with a modifier or without connection it is a link like any other. */
  private fileClicked(event: MouseEvent): NodeChild | undefined {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || !this.online()) return;
    const row = (event.target as Element).closest('[data-testid="node-name"]')?.closest('[data-index]');
    const item = row ? this.items()[Number(row.getAttribute('data-index'))] : undefined;
    return item?.kind === 'file' && item.current ? item : undefined;
  }

  /** Loads pages until the wanted element shows up, selects it and brings it into view. */
  private selectWanted(): void {
    const id = this.wanted();
    const node = this.store.node();
    if (!id || !node || node.id !== this.nodeId) return;
    const index = this.items().findIndex((item) => item.id === id);
    if (index < 0) {
      if (!this.store.complete() && !this.store.loading() && !this.store.failed()) untracked(() => void this.store.loadMore());
      return;
    }
    untracked(() => {
      this.wanted.set(null);
      this.anchor = id;
      this.selected.set(new Set([id]));
      afterNextRender(() => this.list()?.scrollTo(index), { injector: this.injector });
    });
  }

  private keepSelected(items: readonly NodeChild[]): void {
    const present = new Set(items.map((item) => item.id));
    const selected = this.selected();
    const kept = [...selected].filter((id) => present.has(id));
    if (kept.length < selected.size) this.selected.set(new Set(kept));
  }

  private show(nodeId: string): void {
    this.nodeId = nodeId;
    this.thumbnails.clear();
    this.drag.set(null);
    this.clearSelection();
    this.permissions.set(new Map());
    this.range.set({ start: 0, end: 0 });
    this.pressEnd();
    void this.store.open(nodeId);
  }

  /** The node is gone or hidden: to the closest level seen on the way to it, or to the Espacios. */
  private goBack(): void {
    const seen = remembered();
    const ancestors = seen?.id === this.nodeId ? seen.ancestors : [];
    const previous = ancestors.at(-1);
    if (previous) remember(previous, ancestors.slice(0, -1));
    void this.router.navigate(previous ? ['/files', previous] : ['/files'], { replaceUrl: true });
  }
}

/* The readable ancestors of the folder on screen, so that a reload of a folder that is gone can go up. */
function remember(id: string, ancestors: readonly string[]): void {
  sessionStorage.setItem(TRAIL_KEY, JSON.stringify({ id, ancestors }));
}

function remembered(): { id: string; ancestors: string[] } | null {
  try {
    return JSON.parse(sessionStorage.getItem(TRAIL_KEY) ?? 'null');
  } catch {
    return null;
  }
}
