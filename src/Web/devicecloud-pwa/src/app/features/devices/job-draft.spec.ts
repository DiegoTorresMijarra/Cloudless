import { Job } from '../../shared/api/backup-api';
import { draftOf, emptyDraft, requestOf } from './job-draft';

const job = (cron: string | null, extra: Partial<Job> = {}): Job => ({
  id: 'j1',
  deviceId: 'd1',
  name: 'Documentos',
  targetFolderId: 'f1',
  deviceRootNodeId: 'r1',
  deviceRootPath: 'Lucía/Copias/Portátil',
  deviceRootReused: false,
  sources: [{ name: 'Docs', clientPath: 'C:\\Docs', filters: { include: ['*.txt'], exclude: null, maxFileSizeBytes: null, excludeHidden: false } }],
  schedule: cron
    ? { kind: 'cron', intervalMinutes: null, cron, timeZone: 'Europe/Madrid', wifiOnly: true, chargingOnly: false }
    : { kind: 'interval', intervalMinutes: 90, cron: null, timeZone: 'Europe/Madrid', wifiOnly: false, chargingOnly: true },
  filters: { include: null, exclude: ['*.tmp', 'node_modules/**'], maxFileSizeBytes: 1_500_000, excludeHidden: true },
  deleteMode: 'propagate',
  enabled: false,
  runRequestedAt: null,
  revision: 3,
  lastRun: null,
  ...extra,
});

const roundTrip = (j: Job) => requestOf(draftOf(j), j.deviceId, j);

describe('Job form model (issue 0169)', () => {
  it('builds a new Job request from the draft', () => {
    const draft = {
      ...emptyDraft('Europe/Madrid'),
      name: 'Documentos',
      targetFolderId: 'f1',
      sources: [{ name: 'Docs', clientPath: 'C:\\Docs', filters: null }],
      exclude: ' *.tmp \n\nThumbs.db',
      maxSizeMb: 2,
    };
    expect(requestOf(draft, 'd1', null)).toEqual({
      deviceId: 'd1',
      name: 'Documentos',
      targetFolderId: 'f1',
      sources: [{ name: 'Docs', clientPath: 'C:\\Docs', filters: null }],
      schedule: { kind: 'interval', intervalMinutes: 60, cron: null, timeZone: 'Europe/Madrid', wifiOnly: false, chargingOnly: false },
      filters: { include: null, exclude: ['*.tmp', 'Thumbs.db'], maxFileSizeBytes: 2 * 1024 * 1024, excludeHidden: false },
      deleteMode: 'keep',
      enabled: true,
    });
  });

  it.each([
    ['30 2 * * *', 'daily', '02:30', []],
    ['0 8 * * 1,3,5', 'weekly', '08:00', [1, 3, 5]],
    ['0 8 * * 7', 'weekly', '08:00', [0]],
  ])('reads the simple cron %s as %s', (cron, frequency, time, weekdays) => {
    const draft = draftOf(job(cron));
    expect([draft.frequency, draft.time, draft.weekdays]).toEqual([frequency, time, weekdays]);
  });

  it.each(['*/30 * * * *', '0 8 * * 1-5', '0 8 1 * *', '00 08 * * *', '0 8 * * 7', null])(
    'gives back a Job left untouched exactly as it was (cron %s)',
    (cron) => {
      const original = job(cron);
      const request = roundTrip(original);
      expect(request.schedule).toEqual(original.schedule);
      expect(request.filters).toEqual(original.filters);
      expect(request.sources).toEqual(original.sources);
      expect([request.deleteMode, request.enabled, request.name]).toEqual(['propagate', false, 'Documentos']);
    },
  );

  it('keeps a cron the simple form cannot represent as a custom expression', () => {
    const draft = draftOf(job('0 8 1 * *'));
    expect([draft.frequency, draft.cron]).toEqual(['custom', '0 8 1 * *']);
  });

  it('writes a weekly cron when the days change', () => {
    const draft = draftOf(job('0 8 * * 1'));
    expect(requestOf({ ...draft, weekdays: [5, 1] }, 'd1', job('0 8 * * 1')).schedule.cron).toBe('0 8 * * 1,5');
  });
});
