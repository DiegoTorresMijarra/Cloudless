import { Injectable } from '@angular/core';

/** Downloads of files and folders through single-use tickets (pwa.md section 7). */
@Injectable({ providedIn: 'root' })
export class Downloads {
  async file(_nodeId: string): Promise<void> {}

  async zip(_nodeId: string): Promise<void> {}
}
