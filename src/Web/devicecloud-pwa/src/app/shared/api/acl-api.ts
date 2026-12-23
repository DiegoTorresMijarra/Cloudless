import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { NodeAction } from './node-api';

export type PrincipalType = 'user' | 'group';

export interface AclPrincipal {
  readonly type: PrincipalType;
  readonly id: string;
  readonly name: string | null;
}

export interface AclEntry {
  readonly principal: AclPrincipal;
  readonly allow: readonly NodeAction[];
  readonly deny: readonly NodeAction[];
}

export interface InheritedAcl {
  /** Null when the actor cannot read the folder the ACEs come from. */
  readonly nodeId: string | null;
  readonly name: string | null;
  readonly entries: readonly AclEntry[];
}

export interface NodeAcl {
  readonly nodeId: string;
  readonly version: number;
  readonly inheritanceCut: boolean;
  readonly entries: readonly AclEntry[];
  readonly inherited: readonly InheritedAcl[];
  readonly inheritanceStopsAt: string | null;
}

export interface AclTemplate {
  readonly name: 'reader' | 'editor' | 'manager';
  readonly actions: readonly NodeAction[];
}

export type PermissionReason =
  | 'owner'
  | 'superadmin'
  | 'admin_assignment'
  | 'privileged'
  | 'allowed_by_ace'
  | 'denied_by_ace'
  | 'not_granted_by_ace'
  | 'no_ace';

export interface PermissionExplanation {
  readonly nodeId: string;
  readonly principal: AclPrincipal;
  readonly basis: string;
  readonly inheritanceCut: boolean;
  readonly inheritanceCutAt: string | null;
  readonly decidingNodeId: string | null;
  readonly decidedBy: 'individual' | 'groups' | null;
  readonly decidingEntries: readonly AclEntry[];
  readonly actions: readonly { readonly action: NodeAction; readonly allowed: boolean; readonly reason: PermissionReason }[];
}

export interface AceFlags {
  readonly allow: readonly NodeAction[];
  readonly deny: readonly NodeAction[];
}

/** ACL of a Node (`authorization.md` 10.1). Every write sends the version of the last read as `If-Match`. */
@Injectable({ providedIn: 'root' })
export class AclApi {
  private readonly http = inject(HttpClient);

  templates(): Observable<AclTemplate[]> {
    return this.http.get<AclTemplate[]>('/api/acl/templates');
  }

  acl(nodeId: string): Observable<NodeAcl> {
    return this.http.get<NodeAcl>(`${this.url(nodeId)}/acl`);
  }

  putEntry(nodeId: string, type: PrincipalType, id: string, ace: AceFlags, version: number): Observable<unknown> {
    return this.http.put(this.entryUrl(nodeId, type, id), ace, { headers: this.ifMatch(version) });
  }

  deleteEntry(nodeId: string, type: PrincipalType, id: string, version: number): Observable<unknown> {
    return this.http.delete(this.entryUrl(nodeId, type, id), { headers: this.ifMatch(version) });
  }

  setInheritance(nodeId: string, inherit: boolean, version: number): Observable<unknown> {
    return this.http.put(`${this.url(nodeId)}/acl/inheritance`, { inherit }, { headers: this.ifMatch(version) });
  }

  explain(nodeId: string, type: PrincipalType, id: string): Observable<PermissionExplanation> {
    return this.http.get<PermissionExplanation>(`${this.url(nodeId)}/permissions`, {
      params: { principalType: type, principalId: id },
    });
  }

  private url(nodeId: string): string {
    return `/api/nodes/${encodeURIComponent(nodeId)}`;
  }

  private entryUrl(nodeId: string, type: PrincipalType, id: string): string {
    return `${this.url(nodeId)}/acl/entries/${type}/${encodeURIComponent(id)}`;
  }

  private ifMatch(version: number): HttpHeaders {
    return new HttpHeaders({ 'If-Match': `"${version}"` });
  }
}
