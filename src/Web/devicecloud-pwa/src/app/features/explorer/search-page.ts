import { ListRange } from '@angular/cdk/collections';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Subscription, combineLatest } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { ErrorNotifier } from '../../core/http/error-notifier';
import { NodeApi, NodeDetail, SearchResult } from '../../shared/api/node-api';
import { StorageApi } from '../../shared/api/storage-api';
import { Button } from '../../shared/ui/button';
import { VirtualList, VirtualListItem } from '../../shared/ui/virtual-list';
import { NodeIcon } from './node-icon';
import { SearchBox } from './search-box';

const PAGE_SIZE = 50;
const AHEAD = 10;

/** `/files/:nodeId/search?q=`: the elements under a folder whose name contains the term. */
@Component({
  selector: 'app-search-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, NodeIcon, RouterLink, SearchBox, VirtualList, VirtualListItem],
  template: `
    <a class="dc-touch" [routerLink]="['/files', nodeId()]" i18n>Volver a la carpeta</a>
    <h1 class="mt-2 break-words">
      @if (node(); as node) {
        <span i18n>Buscar en {{ node.name }}</span>
      } @else {
        <span i18n>Buscar</span>
      }
    </h1>
    <app-search-box class="mt-3 block" autofocus [initial]="term()" (term)="search($event)" />

    <p class="mt-2" aria-live="polite">
      @if (active()) {
        @if (items().length > 0) {
          @if (complete()) {
            <span i18n>{items().length, plural, =1 {1 resultado} other {{{ items().length }} resultados}}</span>
          } @else {
            <span i18n>Al menos {{ items().length }} resultados</span>
          }
        } @else if (complete()) {
          <span i18n>Sin resultados</span>
        } @else if (!failed()) {
          <span i18n>Buscando…</span>
        }
      }
    </p>

    @if (items().length > 0) {
      <dc-virtual-list [label]="listLabel" [items]="items()" [more]="!complete()" [itemSize]="64" [key]="resultKey" [maxHeight]="maxHeight" (rangeChange)="range.set($event)">
        <ng-template dcVirtualListItem let-item>
          <div class="flex h-full w-full items-center gap-2 border-b border-gray-200 px-1 dark:border-gray-800">
            <app-node-icon [kind]="item.kind" />
            <a data-testid="result-link" class="flex h-full min-w-0 flex-1 flex-col justify-center" [routerLink]="linkOf(item)" [queryParams]="paramsOf(item)">
              <span class="truncate">{{ item.name }}</span>
              <span class="dc-hint truncate">{{ pathOf(item) }}</span>
            </a>
          </div>
        </ng-template>
      </dc-virtual-list>
    }
    @if (failed()) {
      <button dcButton variant="secondary" type="button" class="mt-3" (click)="loadMore()" i18n>Reintentar</button>
    }
  `,
})
export class SearchPage {
  private readonly api = inject(NodeApi);
  private readonly errors = inject(ErrorNotifier);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  protected readonly resultKey = (result: { readonly id: string }) => result.id;
  protected readonly listLabel = $localize`Resultados de la búsqueda`;
  protected readonly maxHeight = Math.max(280, window.innerHeight - 340);
  protected readonly range = signal<ListRange>({ start: 0, end: 0 });
  protected readonly nodeId = signal('');
  protected readonly term = signal('');
  protected readonly node = signal<NodeDetail | null>(null);
  protected readonly items = signal<readonly SearchResult[]>([]);
  protected readonly complete = signal(false);
  protected readonly failed = signal(false);
  private readonly loading = signal(false);
  private readonly min = signal<number | null>(null);
  protected readonly active = computed(() => this.min() !== null && this.term().length >= this.min()!);

  private cursor: string | null = null;
  private request: Subscription | undefined;
  private nodeRequest: Subscription | undefined;

  constructor() {
    inject(StorageApi)
      .limits()
      .pipe(takeUntilDestroyed())
      .subscribe({
        next: (limits) => {
          this.min.set(limits.searchMinChars);
          this.restart();
        },
        error: () => {
          this.min.set(1);
          this.restart();
        },
      });
    combineLatest([this.route.paramMap, this.route.queryParamMap])
      .pipe(takeUntilDestroyed())
      .subscribe(([params, query]) => this.show(params.get('nodeId')!, (query.get('q') ?? '').trim()));
    effect(() => {
      const near = this.range().end >= this.items().length - AHEAD;
      if (near && this.items().length > 0) untracked(() => this.loadMore());
    });
    inject(DestroyRef).onDestroy(() => {
      this.request?.unsubscribe();
      this.nodeRequest?.unsubscribe();
    });
  }

  protected search(term: string): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams: { q: term }, replaceUrl: true });
  }

  protected loadMore(): void {
    if (!this.active() || this.loading() || this.complete()) return;
    this.loading.set(true);
    this.failed.set(false);
    const cursor = this.cursor;
    this.request = this.api.search(this.nodeId(), this.term(), cursor, PAGE_SIZE).subscribe({
      next: (page) => {
        this.items.update((items) => [...items, ...page.items]);
        this.cursor = page.nextCursor;
        this.complete.set(!page.nextCursor);
        this.loading.set(false);
        // An empty page is not the end: ask on until something shows or there is no more.
        if (page.items.length === 0) this.loadMore();
      },
      error: (error) => {
        this.loading.set(false);
        if (cursor !== null && toApiError(error).code === 'invalid_cursor') this.restart();
        else {
          this.failed.set(true);
          this.errors.notify(error);
        }
      },
    });
  }

  protected linkOf(item: SearchResult): string[] {
    return ['/files', item.parentId ?? item.id];
  }

  protected paramsOf(item: SearchResult): { selected: string } | null {
    return item.parentId ? { selected: item.id } : null;
  }

  protected pathOf(item: SearchResult): string {
    return item.path.map((segment) => (segment.hidden ? '…' : segment.name)).join(' / ');
  }

  private show(nodeId: string, term: string): void {
    if (nodeId !== this.nodeId()) {
      this.nodeId.set(nodeId);
      this.node.set(null);
      this.nodeRequest?.unsubscribe();
      this.nodeRequest = this.api.get(nodeId).subscribe({
        next: (node) => this.node.set(node),
        error: (error) => this.errors.notify(error),
      });
    } else if (term === this.term()) return;
    this.term.set(term);
    this.restart();
  }

  /** Drops what there is and the answer on its way, which is of an earlier search. */
  private restart(): void {
    this.request?.unsubscribe();
    this.cursor = null;
    this.items.set([]);
    this.complete.set(false);
    this.failed.set(false);
    this.loading.set(false);
    this.loadMore();
  }
}
