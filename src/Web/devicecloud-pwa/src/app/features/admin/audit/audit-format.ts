import { AuditPrincipal } from '../../../shared/api/audit-api';

/** Levels of `details` that get their own key; deeper values are written as JSON. */
const MAX_DEPTH = 6;

/** `details` of an entry as pairs of text; never as HTML. */
export function detailPairs(details: unknown): [string, string][] {
  if (details === null || details === undefined) return [];
  if (typeof details !== 'object') return [[$localize`valor`, scalar(details)]];
  const pairs: [string, string][] = [];
  const walk = (value: unknown, key: string, depth: number): void => {
    if (value === null || typeof value !== 'object') {
      pairs.push([key, scalar(value)]);
      return;
    }
    const list = Array.isArray(value);
    const children = Object.entries(value);
    if (key !== '' && (children.length === 0 || depth >= MAX_DEPTH)) {
      pairs.push([key, JSON.stringify(value)]);
      return;
    }
    for (const [name, child] of children) {
      walk(child, list ? `${key}[${name}]` : key === '' ? name : `${key}.${name}`, depth + 1);
    }
  };
  walk(details, '', 0);
  return pairs;
}

const scalar = (value: unknown): string => (value === '' ? '""' : String(value));

/** A value the PWA does not know is shown as the server wrote it. */
export function outcomeLabel(outcome: string): string {
  switch (outcome) {
    case 'Succeeded':
      return $localize`Correcto`;
    case 'Failed':
      return $localize`Fallido`;
    case 'Denied':
      return $localize`Denegado`;
    default:
      return outcome;
  }
}

export function principalTypeLabel(type: string): string {
  switch (type) {
    case 'User':
      return $localize`Usuario`;
    case 'Device':
      return $localize`Dispositivo`;
    case 'Token':
      return $localize`Token`;
    case 'Anonymous':
      return $localize`Anónimo`;
    case 'System':
      return $localize`Sistema`;
    default:
      return type;
  }
}

/** Who did it, with the name of the user when it is known and the raw id when not (a deleted account, for example). */
export function principalText({ type, id, userId }: AuditPrincipal, userName: (id: string) => string | null): string {
  if (type === 'User') {
    const user = userId ?? id;
    return user ? (userName(user) ?? `${principalTypeLabel(type)} ${user}`) : principalTypeLabel(type);
  }
  const who = id ? `${principalTypeLabel(type)} ${id}` : principalTypeLabel(type);
  if (!userId) return who;
  const owner = userName(userId) ?? userId;
  return $localize`${who}:principal: de ${owner}:owner:`;
}
