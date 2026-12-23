/* Data for the specs of the Run pages. Not imported by application code. */
import { RunDetail, RunStats, RunSummary } from '../../shared/api/backup-api';

export const stats = (extra: Partial<RunStats> = {}): RunStats => ({
  seen: 10, unchanged: 4, linked: 1, uploaded: 3, uploadedBytes: 2048, linkedBytes: 1024, deleted: 2, deletionPending: 5,
  deletionNotFound: 0, errorsByCode: {}, warningsByCode: {}, skippedChanging: 0, notUploaded: 0, lateCommits: 0, ...extra,
});

export const summary = (id: string, extra: Partial<RunSummary> = {}): RunSummary => ({
  id, state: 'completed', startedAt: '2026-11-20T10:00:00Z', finishedAt: '2026-11-20T10:05:00Z', endReason: null, stats: stats(), ...extra,
});

export const detail = (extra: Partial<RunDetail> = {}): RunDetail => ({
  id: 'run1', jobId: 'j1', state: 'uploading', startedAt: '2026-11-20T10:00:00Z', stats: stats(), ...extra,
});

export const job = {
  id: 'j1', deviceId: 'd1', name: 'Documentos', sources: [{ name: 'Docs', clientPath: null, filters: null }],
};

export const device = { id: 'd1', userId: 'u1', name: 'Portátil', platform: 'windows', status: 'active' };
