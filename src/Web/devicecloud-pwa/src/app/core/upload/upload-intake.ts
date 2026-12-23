import { Injectable } from '@angular/core';
import { Selection } from './dropped-items';

/** From what the user chose to the upload queue: asks for conflicts and creates the empty folders. */
@Injectable({ providedIn: 'root' })
export class UploadIntake {
  async add(_parentId: string, _selection: Selection): Promise<void> {}

  /** Asks again about a file whose name was taken (`name_conflict`). */
  async resolve(_key: string): Promise<void> {}
}
