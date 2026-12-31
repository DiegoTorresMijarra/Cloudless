import { HttpErrorResponse } from '@angular/common/http';

/**
 * True when the server did not answer: no response at all, or the empty 504 that the Angular service worker builds
 * for a request it could not send.
 */
export function isNoResponse(status: number, body: unknown): boolean {
  return status === 0 || (status === 504 && !body);
}

/**
 * True when a request that changes something may have been carried out although it failed: no answer at all, or a
 * 5xx (a proxy that lost the answer, or a failure after the commit).
 */
export function mayHaveBeenDone(status: number): boolean {
  return status === 0 || status >= 500;
}

/** One scope of a `quota_exceeded` answer; `missingBytes` is computed from required and available when absent. */
export interface QuotaShortfall {
  readonly scope: 'space' | 'user';
  readonly missingBytes: number | null;
}

/** Limits of a 413 (`zip_too_large`, `batch_too_large`, `file_too_large`). */
export interface RequestLimitsExceeded {
  readonly maxItems?: number;
  readonly maxFiles?: number;
  readonly maxBytes?: number;
  /** `zip_too_large`: what was counted before stopping. */
  readonly fileCount?: number;
  readonly totalBytes?: number;
}

/** Normalized view of a failed API call: the Problem Details `code`, the password policy `reasons` and `Retry-After`. */
export interface ApiError {
  /** HTTP status; 0 when the server could not be reached. */
  readonly status: number;
  /** Stable error `code` of the Problem Details body (docs/modules/pwa.md section 6), or null. */
  readonly code: string | null;
  /** `reasons` of `password_policy_violation`; empty otherwise. */
  readonly reasons: readonly string[];
  /** Seconds from the `Retry-After` header of a 429 or 503, or null. */
  readonly retryAfterSeconds: number | null;
  /** `aceCount` of `confirmation_required`: the ACEs a group delete would remove. Present only when sent. */
  readonly aceCount?: number;
  /** `affectedVersions` of `confirmation_required`: the earlier Versions a move would take to another Space. */
  readonly affectedVersions?: number;
  /** `affectedTrashedNodes` of `confirmation_required`: the elements of the trash a move would take along. */
  readonly affectedTrashedNodes?: number;
  /** `nodeId` of an error about one Node of a list. Present only when sent. */
  readonly nodeId?: string;
  /** `viaUserId` of `space_reachable_via_user`: the owner whose assignment keeps the Espacio reachable. */
  readonly viaUserId?: string;
  /** Scopes of `quota_exceeded`. Present only when sent. */
  readonly quota?: readonly QuotaShortfall[];
  /** Limits of a 413. Present only when sent. */
  readonly limits?: RequestLimitsExceeded;
  /** `reason` of `invalid_client_path`. Present only when sent. */
  readonly reason?: string;
  /** Name of the source `invalid_client_path` refers to. Present only when sent. */
  readonly source?: string;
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
  const affectedVersions = body?.['affectedVersions'];
  const affectedTrashedNodes = body?.['affectedTrashedNodes'];
  const viaUserId = body?.['viaUserId'];
  const nodeId = body?.['nodeId'];
  const quota = quotaOf(body);
  const limits = limitsOf(body);
  const reason = body?.['reason'];
  const source = body?.['source'];
  return {
    status: error.status,
    code,
    reasons,
    // `account_locked` says the wait in the body, not in the header.
    retryAfterSeconds: retryAfter(error.headers.get('Retry-After')) ?? (typeof body?.['retryAfterSeconds'] === 'number' ? body['retryAfterSeconds'] : null),
    ...(typeof aceCount === 'number' ? { aceCount } : {}),
    ...(typeof affectedVersions === 'number' ? { affectedVersions } : {}),
    ...(typeof affectedTrashedNodes === 'number' ? { affectedTrashedNodes } : {}),
    ...(typeof viaUserId === 'string' ? { viaUserId } : {}),
    ...(typeof nodeId === 'string' ? { nodeId } : {}),
    ...(quota.length > 0 ? { quota } : {}),
    ...(limits !== null ? { limits } : {}),
    ...(typeof reason === 'string' ? { reason } : {}),
    ...(typeof source === 'string' ? { source } : {}),
  };
}

/** `scopes: [...]`, or a single `scope` with its bytes at the root of the body. */
function quotaOf(body: Record<string, unknown> | null): QuotaShortfall[] {
  const scopes: unknown[] = Array.isArray(body?.['scopes']) ? body['scopes'] : [body];
  return scopes.flatMap((entry) => {
    const item = parseBody(entry);
    const scope = item?.['scope'];
    if (scope !== 'space' && scope !== 'user') return [];
    const { missingBytes, requiredBytes, availableBytes } = item!;
    let missing: number | null = typeof missingBytes === 'number' ? missingBytes : null;
    if (missing === null && typeof requiredBytes === 'number' && typeof availableBytes === 'number') {
      missing = Math.max(requiredBytes - availableBytes, 0);
    }
    return [{ scope, missingBytes: missing }];
  });
}

function limitsOf(body: Record<string, unknown> | null): RequestLimitsExceeded | null {
  const limits = (['maxItems', 'maxFiles', 'maxBytes', 'fileCount', 'totalBytes'] as const).flatMap((key) =>
    typeof body?.[key] === 'number' ? [[key, body[key]] as const] : [],
  );
  return limits.length > 0 ? Object.fromEntries(limits) : null;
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
