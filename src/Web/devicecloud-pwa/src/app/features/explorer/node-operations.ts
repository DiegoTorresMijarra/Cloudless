import { Injectable } from '@angular/core';
import { NodeChild } from '../../shared/api/node-api';
import { FolderDestination } from '../../shared/ui/folder-picker';

/** Where the elements an operation acts on are. */
export interface SourceFolder {
  readonly folderId: string;
  readonly spaceId: string;
}

/** Changes to the tree from the explorer. Each resolves with whether the folder on screen must be reloaded. */
@Injectable({ providedIn: 'root' })
export class NodeOperations {
  createFolder(_parentId: string): Promise<boolean> {
    return Promise.resolve(false);
  }

  rename(_item: NodeChild): Promise<boolean> {
    return Promise.resolve(false);
  }

  trash(_items: readonly NodeChild[]): Promise<boolean> {
    return Promise.resolve(false);
  }

  moveWithPicker(_items: readonly NodeChild[], _source: SourceFolder): Promise<boolean> {
    return Promise.resolve(false);
  }

  move(_items: readonly NodeChild[], _source: SourceFolder, _destination: FolderDestination): Promise<boolean> {
    return Promise.resolve(false);
  }
}
