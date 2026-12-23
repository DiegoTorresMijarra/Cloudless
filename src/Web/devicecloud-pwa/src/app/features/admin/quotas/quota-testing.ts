/* Fixtures of the quota specs. Not imported by application code. */
import { ActiveReservation, UserStorage } from '../../../shared/api/quota-api';
import { SpaceDetail } from '../../../shared/api/space-api';
import { Me } from '../../../shared/api/identity-api';
import { UserSummary } from '../../../shared/api/user-admin-api';

export const GB = 1024 ** 3;

export const root: Me = { id: 's1', userName: 'root', displayName: 'Root', role: 'superadmin', principalType: 'user' };
export const marta: Me = { id: 'a1', userName: 'marta', displayName: 'Marta Ruiz', role: 'admin', principalType: 'user' };

export const space = (id: string, name: string, used: number, quota: number | null, reserved = 0): SpaceDetail => ({
  id,
  name,
  kind: 'shared',
  ownerUserId: 'u1',
  rootNodeId: `root-${id}`,
  usage: { usedBytes: used, quotaBytes: quota, percent: null, reservedBytes: reserved },
  state: 'active',
  ownerInactiveSince: null,
  trashDays: 30,
  versioning: { enabled: true, maxVersions: 10, maxAgeDays: null },
  createdAt: '2026-11-01T10:00:00Z',
});

export const user = (id: string, userName: string, displayName: string): UserSummary => ({ id, userName, displayName, role: 'user', status: 'active' });

export const storage = (userId: string, used: number, quota: number | null, reserved = 0): UserStorage => ({
  userId,
  usedBytes: used,
  quotaBytes: quota,
  percent: null,
  reservedBytes: reserved,
  spaces: [],
});

export const reservation = (over: Partial<ActiveReservation> = {}): ActiveReservation => ({
  runId: 'r1',
  jobId: 'j1',
  jobName: 'Fotos del móvil',
  deviceId: 'd1',
  deviceName: 'Pixel de Lucía',
  userId: 'u1',
  userName: 'lucia',
  spaceId: 'sp1',
  spaceName: 'Fotos familia',
  runState: 'uploading',
  startedAt: '2026-12-23T10:00:00Z',
  lastActivityAt: '2026-12-23T10:05:00Z',
  reservedBytes: 3 * GB,
  remainingBytes: 3 * GB,
  expiresAt: '2026-12-24T10:00:00Z',
  ...over,
});
