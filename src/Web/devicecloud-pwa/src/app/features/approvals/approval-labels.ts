import { ApprovalStatus } from '../../shared/api/approvals-api';
import { describeError } from '../../core/http/error-messages';
import { untrustedText } from '../../shared/ui/untrusted-text';

export const clean = (value: string | null | undefined, max = 200) => untrustedText(value ?? '', max);

export const STATUS_LABELS: Readonly<Record<ApprovalStatus, string>> = {
  pending: $localize`Pendiente`,
  executing: $localize`En curso`,
  succeeded: $localize`Hecho`,
  failed: $localize`Fallida`,
  rejected: $localize`Rechazada`,
  cancelled: $localize`Cancelada`,
  expired: $localize`Caducada`,
  interrupted: $localize`Interrumpida`,
};

const REQUESTERS: Readonly<Record<string, string>> = {
  token: $localize`Token de IA`,
  clientGrant: $localize`Cliente OAuth`,
};

export const requesterKind = (kind: string | null | undefined) =>
  kind && Object.hasOwn(REQUESTERS, kind) ? REQUESTERS[kind] : $localize`Credencial de IA`;

export const EXPIRED_TEXT = $localize`Ha caducado; la IA tendrá que pedirla otra vez`;
export const INTERRUPTED_TEXT = $localize`No sabemos si se completó: comprueba el resultado`;

const FAILURES: Readonly<Record<string, string>> = {
  approval_target_changed: $localize`Lo que se iba a cambiar ha cambiado desde la petición; no se ha hecho nada`,
  requester_revoked: $localize`La credencial que lo pidió se ha revocado; no se ha hecho nada`,
  out_of_requester_scope: $localize`Queda fuera de lo que puede hacer quien lo pidió; no se ha hecho nada`,
};

/** Why an approved operation failed: its own codes, or the message of the use case code. */
export function failureText(code: string | null | undefined): string {
  if (!code) return $localize`La operación ha fallado`;
  return FAILURES[code] ?? describeError({ status: 409, code, reasons: [], retryAfterSeconds: null } as unknown as Parameters<typeof describeError>[0]).text;
}

/** Operations that only create something new: the rest, and any unknown one, ask for the checkbox. */
const HARMLESS = new Set(['backup.create_job']);

export const needsCheck = (operation: string) => !HARMLESS.has(operation);
