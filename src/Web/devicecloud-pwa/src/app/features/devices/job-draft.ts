import { Job, JobFilters, JobRequest } from '../../shared/api/backup-api';

export type Frequency = 'interval' | 'daily' | 'weekly' | 'custom';

/** What the form edits. `weekdays` are cron days (0 = Sunday). */
export interface JobDraft {
  name: string;
  targetFolderId: string;
  targetFolderName: string;
  sources: { name: string; clientPath: string; filters: JobFilters | null }[];
  frequency: Frequency;
  intervalMinutes: number;
  time: string;
  weekdays: number[];
  cron: string;
  timeZone: string;
  wifiOnly: boolean;
  chargingOnly: boolean;
  include: string;
  exclude: string;
  maxSizeMb: number | null;
  excludeHidden: boolean;
  deleteMode: 'keep' | 'propagate';
  enabled: boolean;
}

export function emptyDraft(timeZone: string): JobDraft {
  return {
    name: '',
    targetFolderId: '',
    targetFolderName: '',
    sources: [{ name: '', clientPath: '', filters: null }],
    frequency: 'interval',
    intervalMinutes: 60,
    time: '02:00',
    weekdays: [],
    cron: '',
    timeZone,
    wifiOnly: false,
    chargingOnly: false,
    include: '',
    exclude: '',
    maxSizeMb: null,
    excludeHidden: false,
    deleteMode: 'keep',
    enabled: true,
  };
}

/** Skeleton (issue 0169). */
export function draftOf(job: Job): JobDraft {
  return emptyDraft(job.schedule.timeZone);
}

/** Skeleton (issue 0169). `original` is the Job being edited: what the form did not touch goes back as it was. */
export function requestOf(draft: JobDraft, deviceId: string, original: Job | null): JobRequest {
  return {
    deviceId,
    name: draft.name,
    targetFolderId: draft.targetFolderId,
    sources: [],
    schedule: { kind: 'interval', intervalMinutes: null, cron: original ? null : null, timeZone: '', wifiOnly: false, chargingOnly: false },
    filters: null,
    deleteMode: 'keep',
    enabled: draft.enabled,
  };
}
