import { linkDevice } from './devices';
import { accessTokenFor, createActiveUser, userPassword } from './identity';
import { api, createFolder } from './nodes';
import { personalRootNodeId } from './storage';

/** A user with a linked Device and a folder where its Jobs copy (issue 0169). */
export async function setUp(platform: 'windows' | 'linux' | 'android' = 'windows', deviceName = 'Portátil') {
  const user = await createActiveUser('user', 'e2e-jobs');
  const bearer = await accessTokenFor(user.userName, userPassword);
  const device = await linkDevice(bearer, deviceName, platform);
  const rootId = await personalRootNodeId(user.userName);
  const targetId = await createFolder(bearer, rootId, 'Copias');
  const spaces = (await (await api(bearer, 'GET', '/api/spaces')).json()) as { rootNodeId: string; name: string }[];
  const spaceName = spaces.find((s) => s.rootNodeId === rootId)!.name;
  return { user, bearer, deviceId: device.device_id, deviceToken: device.access_token, targetId, spaceName };
}

export const jobBody = (deviceId: string, targetFolderId: string, name = 'Documentos', clientPath = 'C:\\Users\\lucia\\Documentos') => ({
  deviceId,
  name,
  targetFolderId,
  sources: [{ name: 'Docs', clientPath }],
  schedule: { kind: 'interval', intervalMinutes: 60, timeZone: 'Europe/Madrid', wifiOnly: false, chargingOnly: false },
  deleteMode: 'keep',
});

export async function createJob(bearer: string, body: unknown): Promise<string> {
  const response = await api(bearer, 'POST', '/api/backup/jobs', body);
  if (response.status !== 201) throw new Error(`POST /api/backup/jobs answered ${response.status}: ${await response.text()}`);
  return ((await response.json()) as { id: string }).id;
}
