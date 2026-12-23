import { ParamMap, Params } from '@angular/router';
import { AuditFilters } from '../../../shared/api/audit-api';

/** The filters written in the URL. */
export function filtersFromParams(_params: ParamMap): AuditFilters {
  return {};
}

/** What the server receives for the filters of the URL. */
export function auditRequest(_filters: AuditFilters, _superadmin: boolean): AuditFilters {
  return {};
}

export function filterParams(_filters: AuditFilters): Params {
  return {};
}
