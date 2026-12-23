import { Job, JobFilters, JobRequest, JobSchedule } from '../../shared/api/backup-api';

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

const MB = 1024 * 1024;
const SIMPLE_CRON = /^(\d{1,2}) (\d{1,2}) \* \* (\*|[0-7](?:,[0-7])*)$/;

const same = (a: unknown, b: unknown): boolean => JSON.stringify(a) === JSON.stringify(b);
const two = (value: string): string => value.padStart(2, '0');

/** Daily or weekly at a fixed time; anything else stays as a `custom` expression. */
export function readCron(cron: string): Pick<JobDraft, 'frequency' | 'time' | 'weekdays' | 'cron'> {
  const match = SIMPLE_CRON.exec(cron);
  if (!match || Number(match[1]) > 59 || Number(match[2]) > 23) return { frequency: 'custom', time: '02:00', weekdays: [], cron };
  const days = match[3] === '*' ? [] : [...new Set(match[3].split(',').map((d) => Number(d) % 7))].sort((a, b) => a - b);
  return { frequency: days.length ? 'weekly' : 'daily', time: `${two(match[2])}:${two(match[1])}`, weekdays: days, cron };
}

function writeCron(draft: JobDraft): string {
  if (draft.frequency === 'custom') return draft.cron.trim();
  const [hour, minute] = draft.time.split(':').map(Number);
  const days = draft.frequency === 'weekly' ? [...draft.weekdays].sort((a, b) => a - b).join(',') : '*';
  return `${minute} ${hour} * * ${days}`;
}

const lines = (text: string): string[] | null => {
  const list = text.split('\n').map((l) => l.trim()).filter((l) => l !== '');
  return list.length ? list : null;
};

export function draftOf(job: Job): JobDraft {
  const { schedule, filters } = job;
  const base = emptyDraft(schedule.timeZone);
  const cut = job.deviceRootPath.lastIndexOf('/');
  return {
    ...base,
    name: job.name,
    targetFolderId: job.targetFolderId,
    targetFolderName: cut > 0 ? job.deviceRootPath.slice(0, cut) : job.deviceRootPath,
    sources: job.sources.map((s) => ({ name: s.name, clientPath: s.clientPath ?? '', filters: s.filters })),
    ...(schedule.kind === 'cron' ? readCron(schedule.cron ?? '') : { frequency: 'interval' as const }),
    intervalMinutes: schedule.intervalMinutes ?? base.intervalMinutes,
    wifiOnly: schedule.wifiOnly,
    chargingOnly: schedule.chargingOnly,
    include: filters?.include?.join('\n') ?? '',
    exclude: filters?.exclude?.join('\n') ?? '',
    maxSizeMb: filters?.maxFileSizeBytes == null ? null : Math.round((filters.maxFileSizeBytes / MB) * 100) / 100,
    excludeHidden: filters?.excludeHidden ?? false,
    deleteMode: job.deleteMode,
    enabled: job.enabled,
  };
}

/** `original` is the Job being edited: what the form did not touch goes back exactly as it was. */
export function requestOf(draft: JobDraft, deviceId: string, original: Job | null): JobRequest {
  const before = original ? draftOf(original) : null;
  const untouched = (...keys: (keyof JobDraft)[]): boolean => !!before && keys.every((k) => same(before[k], draft[k]));

  const cron = draft.frequency === 'interval'
    ? null
    : untouched('frequency', 'time', 'weekdays', 'cron') ? original!.schedule.cron : writeCron(draft);
  const schedule: JobSchedule = {
    kind: cron === null ? 'interval' : 'cron',
    intervalMinutes: cron === null ? draft.intervalMinutes : null,
    cron,
    timeZone: draft.timeZone.trim(),
    wifiOnly: draft.wifiOnly,
    chargingOnly: draft.chargingOnly,
  };

  let filters: JobFilters | null;
  if (untouched('include', 'exclude', 'maxSizeMb', 'excludeHidden')) {
    filters = original!.filters;
  } else {
    const next: JobFilters = {
      include: lines(draft.include),
      exclude: lines(draft.exclude),
      maxFileSizeBytes: untouched('maxSizeMb')
        ? (original!.filters?.maxFileSizeBytes ?? null)
        : draft.maxSizeMb === null ? null : Math.round(draft.maxSizeMb * MB),
      excludeHidden: draft.excludeHidden,
    };
    filters = next.include || next.exclude || next.maxFileSizeBytes !== null || next.excludeHidden ? next : null;
  }

  return {
    deviceId,
    name: draft.name.trim(),
    targetFolderId: draft.targetFolderId,
    sources: draft.sources.map((s) => ({ name: s.name.trim(), clientPath: s.clientPath, filters: s.filters })),
    schedule,
    filters,
    deleteMode: draft.deleteMode,
    enabled: draft.enabled,
  };
}

/** After a `412`: what the user changed stays, everything else takes the value saved meanwhile. */
export function mergeDraft(base: JobDraft, mine: JobDraft, theirs: JobDraft): JobDraft {
  const merged = { ...theirs };
  for (const key of Object.keys(mine) as (keyof JobDraft)[]) {
    if (!same(base[key], mine[key])) Object.assign(merged, { [key]: mine[key] });
  }
  return merged;
}
