import { Injectable } from '@angular/core';
import { Author } from '../../shared/api/content-api';

export interface AuthorNames {
  readonly users: ReadonlyMap<string, string>;
  readonly devices: ReadonlyMap<string, string>;
  /** Visible prefix of each Token. */
  readonly tokens: ReadonlyMap<string, string>;
}

export function authorLabel(_author: Author | null, _names: AuthorNames): string {
  return '';
}

@Injectable({ providedIn: 'root' })
export class Authors {
  async names(): Promise<AuthorNames> {
    return { users: new Map(), devices: new Map(), tokens: new Map() };
  }
}
