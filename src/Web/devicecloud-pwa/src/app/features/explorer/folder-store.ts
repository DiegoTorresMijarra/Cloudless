import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { ErrorNotifier } from '../../core/http/error-notifier';
import { NodeAction, NodeApi, NodeChild, NodeChildPage, NodeDetail } from '../../shared/api/node-api';

export const PAGE_SIZE = 100;

/**
 * The node on screen and its children (pwa.md section 3): one per page, so it is emptied when the page
 * goes (logout included). Every `open` starts a generation; answers of an earlier one are dropped.
 */
@Injectable()
export class FolderStore {
  private readonly api = inject(NodeApi);
  private readonly errors = inject(ErrorNotifier);
  private generation = 0;
  private cursor: string | null = null;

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

  async open(nodeId: string): Promise<void> {
    const generation = ++this.generation;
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
      void this.loadActions(nodeId, generation);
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
        this.cursor = null;
        this.items.set([]);
        this.loading.set(false);
        await this.loadMore();
      } else {
        this.fail(error);
      }
    }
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
      this.loading.set(false);
    } catch (error) {
      if (generation === this.generation) this.fail(error);
    }
  }

  refreshSoon(): Promise<void> {
    return this.refresh();
  }

  private fail(error: unknown): void {
    this.loading.set(false);
    this.errors.notify(error);
    if (toApiError(error).status === 404) this.missing.set(true);
    else this.failed.set(true);
  }

  private async loadActions(nodeId: string, generation: number): Promise<void> {
    try {
      const { actions } = await firstValueFrom(this.api.myPermissions(nodeId));
      if (generation === this.generation) this.actions.set(new Set(actions));
    } catch {
      // Without them no action is offered; the server checks every operation anyway.
    }
  }
}
