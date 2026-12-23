import { ListRange } from '@angular/cdk/collections';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { NodeAction, NodeApi, NodeChild } from '../../shared/api/node-api';
import { Breadcrumbs } from '../../shared/ui/breadcrumbs';
import { Button } from '../../shared/ui/button';
import { BytesPipe, DateTimePipe } from '../../shared/ui/format';
import { Menu } from '../../shared/ui/menu';
import { VirtualList, VirtualListItem } from '../../shared/ui/virtual-list';
import { crumbs } from './crumbs';
import { FolderStore } from './folder-store';
import { itemMenu } from './item-menu';
import { NodeIcon } from './node-icon';
import { Thumbnails } from './thumbnails';

type SortBy = 'name' | 'size' | 'date';

/** Rows left below the rendered ones that make the next page worth asking for. */
const AHEAD = 10;
const LONG_PRESS_MS = 500;
const TRAIL_KEY = 'dc.explorer.trail';
const NO_ACTIONS: ReadonlySet<NodeAction> = new Set();

/**
 * `/files/:nodeId`: the content of a folder (or the data of a file). The panels of later issues
 * (preview, Versiones, sharing) go next to the list in this page.
 */
@Component({
  selector: 'app-folder-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Breadcrumbs, Button, BytesPipe, DateTimePipe, Menu, NodeIcon, RouterLink, VirtualList, VirtualListItem],
  providers: [FolderStore, Thumbnails],
  template: `
    @if (store.node(); as node) {
      <div class="flex flex-wrap items-center gap-x-3">
        <a data-testid="up" class="dc-touch" [routerLink]="upLink()" i18n>Subir</a>
        <dc-breadcrumbs [items]="trail()" />
      </div>
      <h1 class="mt-2 break-words">{{ node.name }}</h1>

      @if (node.kind === 'file') {
        <dl class="dc-card mt-4 grid grid-cols-[auto_1fr] gap-x-4 gap-y-2">
          @if (node.current; as current) {
            <dt i18n>Tamaño</dt>
            <dd>{{ current.size | dcBytes }}</dd>
            <dt i18n>Subido</dt>
            <dd>{{ current.uploadedAt | dcDate }}</dd>
          }
        </dl>
      } @else {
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
          }
        </div>

        @if (items().length > 0) {
          <dc-virtual-list
            [label]="listLabel"
            [items]="items()"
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
                (keydown)="onKey($event, index)"
                (pointerdown)="pressStart($event, item, index)"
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
                    (change)="toggle(item, index)"
                  />
                </label>
                @if (thumbnailOf(item); as url) {
                  <img class="size-10 shrink-0 rounded object-cover" alt="" [src]="url" />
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
        } @else if (store.complete()) {
          <p class="dc-hint mt-4" i18n>Esta carpeta está vacía.</p>
        }
        @if (store.loading()) {
          <p class="dc-hint mt-2" i18n>Cargando…</p>
        }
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
  protected readonly store = inject(FolderStore);
  private readonly thumbnails = inject(Thumbnails);
  private readonly api = inject(NodeApi);
  private readonly router = inject(Router);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  private nodeId = '';
  protected readonly listLabel = $localize`Contenido de la carpeta`;
  protected readonly maxHeight = Math.max(280, window.innerHeight - 320);
  protected readonly range = signal<ListRange>({ start: 0, end: 0 });
  protected readonly sortBy = signal<SortBy>('name');
  protected readonly selected = signal<ReadonlySet<string>>(new Set());
  private readonly permissions = signal<ReadonlyMap<string, ReadonlySet<NodeAction>>>(new Map());
  private anchor = 0;

  protected pressed = false;
  private longPressed = false;
  private pressTimer: ReturnType<typeof setTimeout> | undefined;
  private pressOrigin = { x: 0, y: 0 };

  /** The loaded children in the order on screen: the server sorts by name, the other orders only move these. */
  protected readonly items = computed(() => {
    const items = this.store.items();
    const by = this.sortBy();
    if (by === 'name') return items;
    const key = (item: NodeChild) => (by === 'size' ? (item.current?.size ?? -1) : Date.parse(this.dateOf(item)));
    return [...items].sort((a, b) => key(b) - key(a));
  });
  protected readonly trail = computed(() => crumbs(this.store.node()?.path ?? []));
  protected readonly upLink = computed<readonly string[]>(() => {
    const node = this.store.node();
    if (node?.parentId) return ['/files', node.parentId];
    // Hidden ancestors: the way in was «Compartido conmigo». Otherwise this is the root of an Espacio.
    return (node?.path.length ?? 0) > 1 ? ['/shared'] : ['/files'];
  });

  constructor() {
    // Capture phase: the click that follows a long press must stop before `routerLink` or the checkbox see it.
    this.host.nativeElement.addEventListener('click', (event) => this.swallowAfterLongPress(event), true);
    inject(ActivatedRoute)
      .paramMap.pipe(takeUntilDestroyed())
      .subscribe((params) => this.show(params.get('nodeId')!));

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
  async drop(_item: NodeChild, _point: { x: number; y: number }): Promise<void> {}

  protected retry(): void {
    if (this.store.node()) void this.store.loadMore();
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

  protected menuLabel(item: NodeChild): string {
    return $localize`Acciones de ${item.name}:name:`;
  }

  protected menuOf(item: NodeChild) {
    return itemMenu(item, this.permissions().get(item.id) ?? NO_ACTIONS);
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
  }

  protected toggle(item: NodeChild, index: number): void {
    this.anchor = index;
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
      if (this.selected().size === 0) this.anchor = index;
      const [from, to] = [Math.min(this.anchor, target), Math.max(this.anchor, target)];
      this.selected.set(new Set(items.slice(from, to + 1).map((i) => i.id)));
    }
    next.focus();
  }

  protected pressStart(event: PointerEvent, item: NodeChild, index: number): void {
    this.longPressed = false;
    if (event.pointerType === 'mouse') return;
    this.pressed = true;
    this.pressOrigin = { x: event.clientX, y: event.clientY };
    clearTimeout(this.pressTimer);
    this.pressTimer = setTimeout(() => {
      this.longPressed = true;
      this.toggle(item, index);
    }, LONG_PRESS_MS);
  }

  protected pressMove(event: PointerEvent): void {
    if (this.pressed && Math.hypot(event.clientX - this.pressOrigin.x, event.clientY - this.pressOrigin.y) > 10) this.pressEnd();
  }

  protected pressEnd(): void {
    this.pressed = false;
    clearTimeout(this.pressTimer);
  }

  private swallowAfterLongPress(event: Event): void {
    if (!this.longPressed) return;
    this.longPressed = false;
    event.preventDefault();
    event.stopPropagation();
  }

  private show(nodeId: string): void {
    this.nodeId = nodeId;
    this.thumbnails.clear();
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
