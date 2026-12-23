import { RunStats } from '../../shared/api/backup-api';

export const errorCount = (stats: RunStats): number => Object.values(stats.errorsByCode).reduce((sum, n) => sum + n, 0);
