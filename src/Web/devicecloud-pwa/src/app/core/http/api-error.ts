import { HttpErrorResponse } from '@angular/common/http';

/** Normalized view of a failed API call: the Problem Details `code`, the password policy `reasons` and `Retry-After`. */
export interface ApiError {
  /** HTTP status; 0 when the server could not be reached. */
  readonly status: number;
  /** Stable error `code` of the Problem Details body (docs/modules/pwa.md section 6), or null. */
  readonly code: string | null;
  /** `reasons` of `password_policy_violation`; empty otherwise. */
  readonly reasons: readonly string[];
  /** Seconds from the `Retry-After` header of a 429, or null. */
  readonly retryAfterSeconds: number | null;
  /** `aceCount` of `confirmation_required`: the ACEs a group delete would remove. Present only when sent. */
  readonly aceCount?: number;
  /** `viaUserId` of `space_reachable_via_user`: the owner whose assignment keeps the Espacio reachable. */
  readonly viaUserId?: string;
}

export function toApiError(error: unknown): ApiError {
  if (!(error instanceof HttpErrorResponse)) {
    return { status: 0, code: null, reasons: [], retryAfterSeconds: null };
  }
  const body = parseBody(error.error);
  const code = typeof body?.['code'] === 'string' ? body['code'] : null;
  const rawReasons = body?.['reasons'];
  const reasons = Array.isArray(rawReasons) ? rawReasons.filter((r): r is string => typeof r === 'string') : [];
  const aceCount = body?.['aceCount'];
  const viaUserId = body?.['viaUserId'];
  return {
    status: error.status,
    code,
    reasons,
    retryAfterSeconds: retryAfter(error.headers.get('Retry-After')),
    ...(typeof aceCount === 'number' ? { aceCount } : {}),
    ...(typeof viaUserId === 'string' ? { viaUserId } : {}),
  };
}

function parseBody(body: unknown): Record<string, unknown> | null {
  if (typeof body === 'string') {
    try {
      body = JSON.parse(body);
    } catch {
      return null;
    }
  }
  return body !== null && typeof body === 'object' && !Array.isArray(body) ? (body as Record<string, unknown>) : null;
}

function retryAfter(value: string | null): number | null {
  if (value === null || !/^\d+$/.test(value.trim())) return null;
  return Number(value.trim());
}
