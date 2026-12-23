import { JobSchedule } from '../../shared/api/backup-api';
import { readCron } from './job-draft';

/** Cron day numbers, listed from Monday. */
export const WEEKDAYS = [
  { value: 1, label: $localize`Lunes` },
  { value: 2, label: $localize`Martes` },
  { value: 3, label: $localize`Miércoles` },
  { value: 4, label: $localize`Jueves` },
  { value: 5, label: $localize`Viernes` },
  { value: 6, label: $localize`Sábado` },
  { value: 0, label: $localize`Domingo` },
];

const RUN_STATES: Readonly<Record<string, string>> = {
  planning: $localize`Preparando`,
  uploading: $localize`Subiendo`,
  completed: $localize`Completada`,
  completed_with_errors: $localize`Completada con errores`,
  failed: $localize`Fallida`,
  cancelled: $localize`Cancelada`,
  abandoned: $localize`Abandonada`,
};

export const runStateLabel = (state: string): string => RUN_STATES[state] ?? $localize`Estado desconocido`;

export function scheduleText(schedule: JobSchedule): string {
  if (schedule.kind === 'interval') return $localize`Cada ${schedule.intervalMinutes}:minutes: minutos`;
  const read = readCron(schedule.cron ?? '');
  if (read.frequency === 'daily') return $localize`Cada día a las ${read.time}:time: (${schedule.timeZone}:zone:)`;
  if (read.frequency === 'weekly') {
    const days = WEEKDAYS.filter((d) => read.weekdays.includes(d.value)).map((d) => d.label).join(', ');
    return $localize`${days}:days: a las ${read.time}:time: (${schedule.timeZone}:zone:)`;
  }
  return $localize`Según la expresión cron «${schedule.cron}:cron:» (${schedule.timeZone}:zone:)`;
}
