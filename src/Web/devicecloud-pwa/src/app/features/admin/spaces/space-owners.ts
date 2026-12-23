import { Me } from '../../../shared/api/identity-api';
import { UserSummary } from '../../../shared/api/user-admin-api';

type Owner = Pick<UserSummary, 'id' | 'userName' | 'displayName'>;

export const userLabel = (user: Owner): string => `${user.displayName} (${user.userName})`;

/**
 * People offered as owner of a Space: the active users the API lists plus the actor, whom `/api/admin/users` leaves out
 * for an admin. `inactive` adds the other accounts, to filter by an owner who was deactivated.
 */
export function ownerChoices(users: readonly UserSummary[], actor: Me | null, { inactive = false } = {}): Owner[] {
  const listed: Owner[] = users.filter((user) => inactive || user.status === 'active');
  const self = actor && !users.some((user) => user.id === actor.id) ? [actor] : [];
  return [...listed, ...self].sort((a, b) => a.displayName.localeCompare(b.displayName, 'es'));
}

/** Name of an owner; an admin cannot resolve people they do not manage. */
export function ownerName(id: string, users: readonly UserSummary[], actor: Me | null): string {
  if (actor?.id === id) return actor.displayName;
  return users.find((user) => user.id === id)?.displayName ?? $localize`Otra persona`;
}
