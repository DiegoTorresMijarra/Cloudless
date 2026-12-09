import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';

export type AssignmentOrigin = 'manual' | 'created_by_admin' | 'role_changed' | 'space_deleted' | 'owner_assigned';

export interface SpaceAssignment {
  readonly spaceId: string;
  readonly name: string;
  readonly origin: AssignmentOrigin;
  readonly assignedAt?: string | null;
  readonly viaUserId?: string | null;
}

export interface UserAssignment {
  readonly userId: string;
  readonly userName: string;
  readonly origin: AssignmentOrigin;
  readonly assignedAt: string;
}

export interface AdminAssignments {
  readonly spaces: SpaceAssignment[];
  readonly users: UserAssignment[];
}

export interface SpaceOption {
  readonly id: string;
  readonly name: string;
}

const adminUrl = (adminId: string): string => `/api/admin/admins/${encodeURIComponent(adminId)}/assignments`;

/** Admin assignments (authorization.md section 10.3). Only the superadmin writes; an admin reads their own. */
@Injectable({ providedIn: 'root' })
export class AssignmentApi {
  private readonly http = inject(HttpClient);

  listFor(adminId: string): Observable<AdminAssignments> {
    return this.http.get<AdminAssignments>(adminUrl(adminId));
  }

  mine(): Observable<AdminAssignments> {
    return this.http.get<AdminAssignments>('/api/me/assignments');
  }

  assignSpace(adminId: string, spaceId: string): Observable<void> {
    return this.http.put<void>(`${adminUrl(adminId)}/spaces/${encodeURIComponent(spaceId)}`, null);
  }

  unassignSpace(adminId: string, spaceId: string): Observable<void> {
    return this.http.delete<void>(`${adminUrl(adminId)}/spaces/${encodeURIComponent(spaceId)}`);
  }

  assignUser(adminId: string, userId: string): Observable<void> {
    return this.http.put<void>(`${adminUrl(adminId)}/users/${encodeURIComponent(userId)}`, null);
  }

  unassignUser(adminId: string, userId: string): Observable<void> {
    return this.http.delete<void>(`${adminUrl(adminId)}/users/${encodeURIComponent(userId)}`);
  }

  /** Espacios a superadmin can assign (`GET /api/spaces`), reduced to what the selector needs. */
  listSpaces(): Observable<SpaceOption[]> {
    return this.http
      .get<SpaceOption[]>('/api/spaces')
      .pipe(map((spaces) => spaces.map((space) => ({ id: space.id, name: space.name }))));
  }
}
