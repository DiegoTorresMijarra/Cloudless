import { Injectable, signal } from '@angular/core';
import { NodeAction, NodeChild, NodeDetail } from '../../shared/api/node-api';

export const PAGE_SIZE = 100;

/** The folder on screen (pwa.md section 3): one per page, so it is emptied when the page goes (logout included). */
@Injectable()
export class FolderStore {
  readonly node = signal<NodeDetail | null>(null);
  readonly items = signal<readonly NodeChild[]>([]);
  readonly actions = signal<ReadonlySet<NodeAction>>(new Set());
  readonly loading = signal(false);
  readonly complete = signal(false);
  readonly failed = signal(false);
  readonly missing = signal(false);

  open(_nodeId: string): Promise<void> {
    return Promise.resolve();
  }

  loadMore(): Promise<void> {
    return Promise.resolve();
  }
}
