import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { ErrorNotifier } from '../../core/http/error-notifier';
import { NodeAction, NodeApi, NodeChild, NodeChildPage, NodeDetail } from '../../shared/api/node-api';

export const PAGE_SIZE = 100;
/** Least time between two of the readings that `refreshSoon` groups. */
const REFRESH_INTERVAL_MS = 2000;

/**
 * The node on screen and its children (pwa.md section 3): one per page, so it is emptied when the page
 * goes (logout included). Every `open` starts a generation; answers of an earlier one are dropped.
 */
@Injectable()
export class FolderStore {
  private readonly api = inject(NodeApi);
  private readonly errors = inject(ErrorNotifier);
  private generation = 0;
  /** One per `open`: the permissions belong to the node on screen, not to one reading of its children. */
  private opening = 0;
  /** The last reload failed: what is on screen is old, even if every page of it was read. */
  private outdated = false;
  private cursor: string | null = null;
  private stale = false;
  private draining: Promise<void> | null = null;

  readonly node = signal<NodeDetail | null>(null);
  readonly items = signal<readonly NodeChild[]>([]);
  /** What the caller may do on the node on screen. */
  readonly actions = signal<ReadonlySet<NodeAction>>(new Set());
  readonly loading = signal(false);
  /** There are no more pages to ask for. */
  readonly complete = signal(false);
  readonly failed = signal(false);
  /** The node does not exist or cannot be read. */
  readonly missing = signal(false);

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.stale = false));
  }

  async open(nodeId: string): Promise<void> {
    const generation = ++this.generation;
    const opening = ++this.opening;
    this.stale = false;
    this.outdated = false;
    this.cursor = null;
    this.node.set(null);
    this.items.set([]);
    this.actions.set(new Set());
    this.complete.set(false);
    this.failed.set(false);
    this.missing.set(false);
    this.loading.set(true);
    try {
      const node = await firstValueFrom(this.api.get(nodeId));
      if (generation !== this.generation) return;
      this.node.set(node);
      this.loading.set(false);
      void this.loadActions(nodeId, opening);
      if (node.kind === 'file') this.complete.set(true);
      else await this.loadMore();
    } catch (error) {
      if (generation === this.generation) this.fail(error);
    }
  }

  /** The next page; does nothing while one is on its way or when there are no more. */
  async loadMore(): Promise<void> {
    const node = this.node();
    if (!node || this.loading() || this.complete()) return;
    const generation = this.generation;
    this.loading.set(true);
    this.failed.set(false);
    try {
      const page = await firstValueFrom(this.api.children(node.id, this.cursor, PAGE_SIZE));
      if (generation !== this.generation) return;
      this.items.update((items) => [...items, ...page.items]);
      this.cursor = page.nextCursor;
      this.complete.set(page.nextCursor === null);
      this.loading.set(false);
    } catch (error) {
      if (generation !== this.generation) return;
      if (this.cursor !== null && toApiError(error).code === 'invalid_cursor') {
        // From the start, without emptying the screen meanwhile.
        this.loading.set(false);
        await this.refresh();
      } else {
        this.fail(error);
      }
    }
  }

  /** Repeats what failed: the reload, or else the next page. */
  retry(): Promise<void> {
    return this.outdated ? this.refresh() : this.loadMore();
  }

  /** After a change: asks again for at least what was loaded, without emptying the screen meanwhile. */
  async refresh(): Promise<void> {
    const node = this.node();
    if (!node) return;
    const generation = ++this.generation;
    const wanted = this.items().length;
    this.loading.set(true);
    this.failed.set(false);
    try {
      // A file has no children: what changes is its current Version.
      if (node.kind === 'file') {
        const fresh = await firstValueFrom(this.api.get(node.id));
        if (generation !== this.generation) return;
        this.node.set(fresh);
        this.outdated = false;
        this.loading.set(false);
        return;
      }
      const items: NodeChild[] = [];
      let cursor: string | null = null;
      do {
        const page: NodeChildPage = await firstValueFrom(this.api.children(node.id, cursor, PAGE_SIZE));
        if (generation !== this.generation) return;
        items.push(...page.items);
        cursor = page.nextCursor;
      } while (cursor !== null && items.length < wanted);
      this.items.set(items);
      this.cursor = cursor;
      this.complete.set(cursor === null);
      this.outdated = false;
      this.loading.set(false);
    } catch (error) {
      if (generation !== this.generation) return;
      this.outdated = true;
      this.fail(error);
    }
  }

  /**
   * `refresh` for changes that arrive in bursts (uploads): one reading at a time, spaced out, and always one after
   * the last change.
   */
  refreshSoon(): Promise<void> {
    this.stale = true;
    this.draining ??= this.drain().finally(() => (this.draining = null));
    return this.draining;
  }

  private async drain(): Promise<void> {
    while (this.stale) {
      this.stale = false;
      const started = Date.now();
      await this.refresh();
      const rest = REFRESH_INTERVAL_MS - (Date.now() - started);
      await new Promise((resolve) => setTimeout(resolve, Math.max(0, rest)));
    }
  }

  private fail(error: unknown): void {
    this.loading.set(false);
    this.errors.notify(error);
    if (toApiError(error).status === 404) this.missing.set(true);
    else this.failed.set(true);
  }

  private async loadActions(nodeId: string, opening: number): Promise<void> {
    try {
      const { actions } = await firstValueFrom(this.api.myPermissions(nodeId));
      if (opening === this.opening) this.actions.set(new Set(actions));
    } catch {
      // Without them no action is offered; the server checks every operation anyway.
    }
  }
}
