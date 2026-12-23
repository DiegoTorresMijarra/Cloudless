import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export interface DirectoryUser {
  readonly id: string;
  readonly name: string;
  readonly displayName: string | null;
}

export interface DirectoryPrincipal {
  readonly type: 'user' | 'group';
  readonly id: string;
  readonly name: string;
  /** Null for groups. */
  readonly displayName: string | null;
}

/** The directory of principals (authorization.md 10.1): active Users, fifty at most. */
@Injectable({ providedIn: 'root' })
export class DirectoryApi {
  private readonly http = inject(HttpClient);

  users(): Observable<DirectoryUser[]> {
    return this.http.get<DirectoryUser[]>('/api/directory/principals', { params: { type: 'user' } });
  }

  /** Users and groups whose name matches (`authorization.md` 10.1). */
  search(q: string): Observable<DirectoryPrincipal[]> {
    return this.http.get<DirectoryPrincipal[]>('/api/directory/principals', { params: { q } });
  }
}
