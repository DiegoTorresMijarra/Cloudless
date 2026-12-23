import { Injectable, signal } from '@angular/core';
import { NodeChild } from '../../shared/api/node-api';

export const THUMBNAIL_CONCURRENCY = 4;

/** Object URLs of the thumbnails of the visible rows, revoked when the folder is left. */
@Injectable()
export class Thumbnails {
  /** URL by Versión id. */
  readonly urls = signal<ReadonlyMap<string, string>>(new Map());

  /** Asks for the thumbnails of the files on screen; the ones that left it and were not asked yet are dropped. */
  want(_visible: readonly NodeChild[]): void {}

  clear(): void {}
}
