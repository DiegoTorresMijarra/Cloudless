import { Injectable, OnDestroy, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { NodeApi, NodeChild } from '../../shared/api/node-api';

export const THUMBNAIL_CONCURRENCY = 4;

/** Object URLs of the thumbnails of the visible rows, revoked when the folder is left. */
@Injectable()
export class Thumbnails implements OnDestroy {
  private readonly api = inject(NodeApi);
  private generation = 0;
  private queue: NodeChild[] = [];
  private readonly pending = new Set<string>();
  private readonly unavailable = new Set<string>();

  /** URL by Versión id. */
  readonly urls = signal<ReadonlyMap<string, string>>(new Map());

  /** Asks for the thumbnails of the files on screen; the ones that left it and were not asked yet are dropped. */
  want(visible: readonly NodeChild[]): void {
    this.queue = visible.filter((item) => {
      const version = item.current?.versionId;
      return (
        item.kind === 'file' &&
        !!version &&
        !this.urls().has(version) &&
        !this.pending.has(version) &&
        !this.unavailable.has(version)
      );
    });
    this.pump();
  }

  clear(): void {
    this.generation++;
    this.queue = [];
    this.pending.clear();
    this.unavailable.clear();
    for (const url of this.urls().values()) URL.revokeObjectURL(url);
    this.urls.set(new Map());
  }

  ngOnDestroy(): void {
    this.clear();
  }

  private pump(): void {
    while (this.pending.size < THUMBNAIL_CONCURRENCY) {
      const item = this.queue.shift();
      if (!item) return;
      void this.fetch(item.id, item.current!.versionId);
    }
  }

  private async fetch(nodeId: string, versionId: string): Promise<void> {
    const generation = this.generation;
    this.pending.add(versionId);
    try {
      const blob = await firstValueFrom(this.api.thumbnail(nodeId, versionId));
      if (generation !== this.generation) return;
      // Only the format the server makes: nothing else gets an object URL of this origin.
      if (blob.type === 'image/webp') {
        this.urls.update((urls) => new Map(urls).set(versionId, URL.createObjectURL(blob)));
      } else {
        this.unavailable.add(versionId);
      }
    } catch (error) {
      // A missing thumbnail is not asked again; a passing failure is, when the row is wanted again.
      if (generation === this.generation && toApiError(error).status === 404) this.unavailable.add(versionId);
    } finally {
      if (generation === this.generation) {
        this.pending.delete(versionId);
        this.pump();
      }
    }
  }
}
