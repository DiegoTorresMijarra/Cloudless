import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export type SettingKind = 'Integer' | 'Bytes' | 'Duration' | 'Boolean' | 'Percent' | 'Composite';

/** Range of one value: a setting, or one field of a composite one. `min` and `max` are numbers, or ISO 8601 text for a duration. */
export interface ValueSchema {
  readonly min: unknown;
  readonly max: unknown;
  readonly nullable: boolean;
}

export interface FieldSchema extends ValueSchema {
  readonly name: string;
  readonly kind: SettingKind;
}

export interface SettingSchema extends ValueSchema {
  readonly fields: readonly FieldSchema[] | null;
}

/** One row of `GET /api/admin/settings` (settings.md section 9). `value` is the value in force. */
export interface Setting {
  readonly key: string;
  readonly module: string;
  readonly kind: SettingKind;
  readonly value: unknown;
  readonly defaultValue: unknown;
  readonly source: 'Default' | 'Environment' | 'Edited';
  readonly configuredValue: unknown;
  readonly envDiffers: boolean;
  readonly invalid: boolean;
  readonly updatedAt: string | null;
  readonly updatedBy: { readonly id: string; readonly userName: string } | null;
  readonly version: number;
  readonly schema: SettingSchema;
}

/** `/api/admin/settings`: the business settings, only for a superadmin (ADR-0029). */
@Injectable({ providedIn: 'root' })
export class SettingsApi {
  private readonly http = inject(HttpClient);

  list(): Observable<Setting[]> {
    return this.http.get<Setting[]>('/api/admin/settings');
  }

  update(key: string, value: unknown, version: number): Observable<unknown> {
    return this.http.put(this.url(key), { value }, { headers: this.ifMatch(version) });
  }

  /** Back to the value of the configuration of the server, or to the default when there is none. */
  reset(key: string, version: number): Observable<unknown> {
    return this.http.post(`${this.url(key)}/reset`, null, { headers: this.ifMatch(version) });
  }

  private url(key: string): string {
    return `/api/admin/settings/${encodeURIComponent(key)}`;
  }

  private ifMatch(version: number): HttpHeaders {
    return new HttpHeaders({ 'If-Match': `"${version}"` });
  }
}

/** One broken rule of `400 invalid_setting_value` (settings.md section 9). */
export interface RuleViolation {
  readonly rule: string;
  readonly message: string;
}

/** The `errors` of the Problem Details of a rejected change; empty for any other failure. */
export function ruleViolations(error: unknown): readonly RuleViolation[] {
  const errors = (error as { error?: { errors?: unknown } } | null)?.error?.errors;
  if (!Array.isArray(errors)) return [];
  return errors.filter((item): item is RuleViolation => typeof item?.rule === 'string' && typeof item?.message === 'string');
}
