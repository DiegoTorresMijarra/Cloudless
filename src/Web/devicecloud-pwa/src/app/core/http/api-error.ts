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
}

export function toApiError(_error: unknown): ApiError {
  return { status: -1, code: null, reasons: [], retryAfterSeconds: null };
}
