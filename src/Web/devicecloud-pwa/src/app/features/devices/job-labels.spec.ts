import { JobSchedule } from '../../shared/api/backup-api';
import { scheduleText } from './job-labels';

const cron = (value: string): JobSchedule => ({
  kind: 'cron', intervalMinutes: null, cron: value, timeZone: 'Europe/Madrid', wifiOnly: false, chargingOnly: false,
});

describe('scheduleText', () => {
  it('says the time of a daily Job', () => {
    expect(scheduleText(cron('30 2 * * *'))).toBe('Cada día a las 02:30 (Europe/Madrid)');
  });

  it('says the days, from Monday, and the time of a weekly Job', () => {
    expect(scheduleText(cron('0 21 * * 0,1,3'))).toBe('Lunes, Miércoles, Domingo a las 21:00 (Europe/Madrid)');
  });

  it('keeps the expression when the simple form cannot hold it', () => {
    expect(scheduleText(cron('*/5 1-3 * * *'))).toBe('Según la expresión cron «*/5 1-3 * * *» (Europe/Madrid)');
  });
});
