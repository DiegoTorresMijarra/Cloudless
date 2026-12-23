import { ParamMap, Params } from '@angular/router';
import { AUDIT_FILTER_KEYS, AuditFilters } from '../../../shared/api/audit-api';

/** The filters written in the URL: only the known ones, trimmed and not empty. */
export function filtersFromParams(params: ParamMap): AuditFilters {
  return clean((key) => params.get(key));
}

export function filterParams(filters: AuditFilters): Params {
  return clean((key) => filters[key]);
}

/**
 * What the server receives. The days of the URL are local ones: `from` is their first instant and `to` their last one (the
 * server compares inclusively, in microseconds). Only the superadmin filters by who created the account.
 */
export function auditRequest(filters: AuditFilters, superadmin: boolean): AuditFilters {
  const { from, to, targetCreatedBy, ...rest } = filters;
  return {
    ...rest,
    ...(from ? { from: localDay(from)?.toISOString() ?? from } : {}),
    ...(to ? { to: endOfDay(to) ?? to } : {}),
    ...(superadmin && targetCreatedBy ? { targetCreatedBy } : {}),
  };
}

function clean(value: (key: (typeof AUDIT_FILTER_KEYS)[number]) => string | null | undefined): AuditFilters {
  const filters: AuditFilters = {};
  for (const key of AUDIT_FILTER_KEYS) {
    const text = value(key)?.trim();
    if (text) filters[key] = text;
  }
  return filters;
}

/** Local midnight of a `yyyy-mm-dd` day, or null when the text is not one. */
function localDay(value: string, offset = 0): Date | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!match) return null;
  const [year, month, day] = [Number(match[1]), Number(match[2]) - 1, Number(match[3])];
  const check = new Date(year, month, day);
  if (check.getFullYear() !== year || check.getMonth() !== month || check.getDate() !== day) return null;
  return new Date(year, month, day + offset);
}

/** Taken from the next midnight, so a day of 23 or 25 hours keeps all of them. */
function endOfDay(value: string): string | null {
  const next = localDay(value, 1);
  return next ? new Date(next.getTime() - 1).toISOString().replace('.999Z', '.999999Z') : null;
}
