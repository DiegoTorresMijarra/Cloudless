/* Fixtures of the Space specs. Not imported by application code. */
import { Me } from '../../../shared/api/identity-api';
import { SpaceDetail } from '../../../shared/api/space-api';
import { UserSummary } from '../../../shared/api/user-admin-api';

export const root: Me = { id: 's1', userName: 'root', displayName: 'Root', role: 'superadmin', principalType: 'user' };
export const marta: Me = { id: 'a1', userName: 'marta', displayName: 'Marta Ruiz', role: 'admin', principalType: 'user' };

export const users: UserSummary[] = [
  { id: 'u1', userName: 'lucia', displayName: 'Lucía García', role: 'user', status: 'active' },
  { id: 'u2', userName: 'pablo', displayName: 'Pablo Gil', role: 'user', status: 'active' },
  { id: 'u3', userName: 'ana', displayName: 'Ana Sanz', role: 'user', status: 'deactivated' },
];

export const space = (over: Partial<SpaceDetail> = {}): SpaceDetail => ({
  id: 'sp1',
  name: 'Fotos familia',
  kind: 'shared',
  ownerUserId: 'u1',
  rootNodeId: 'n1',
  usage: { usedBytes: 0, quotaBytes: 53_687_091_200, percent: 0, reservedBytes: 0 },
  state: 'active',
  ownerInactiveSince: null,
  trashDays: 30,
  versioning: { enabled: true, maxVersions: 10, maxAgeDays: null },
  createdAt: '2026-11-01T10:00:00Z',
  ...over,
});
