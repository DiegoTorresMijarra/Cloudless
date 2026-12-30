using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Backup.Infrastructure;

/// <summary>
/// <see cref="IBackupUnitOfWork"/> over the scoped <see cref="BackupDbContext"/> (backup.md section 6.14): one transaction, repeated from
/// scratch on deadlock (<c>40P01</c>) or serialization failure (<c>40001</c>) with exponential waits and jitter.
/// </summary>
internal sealed class BackupUnitOfWork(BackupDbContext db, IBackupSettings settings, TimeProvider time) : IBackupUnitOfWork
{
    /// <summary>Each wait is this many times longer than the previous one.</summary>
    private const int Growth = 4;

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work(ct); // nested: the outer unit of work owns the retry

        var retry = settings.Current.TransactionRetry;
        var attempts = Math.Max(1, retry.MaxAttempts);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var result = await work(ct);
                await db.SaveTranslatedAsync(ct);
                // Last moment at which a cancellation can still save nothing. A COMMIT cancelled half way has an unknown outcome, so it is not.
                ct.ThrowIfCancellationRequested();
                await tx.CommitAsync(CancellationToken.None);
                return result;
            }
            catch (Exception e)
            {
                // The transaction was rolled back: what the failed attempt read or added is gone, so the context forgets it too.
                db.ChangeTracker.Clear();
                if (!PersistenceErrors.IsRetryable(e) || ct.IsCancellationRequested)
                    throw;
                if (attempt >= attempts)
                    throw new BackupBusyException(
                        $"The transaction was aborted {attempts} time(s) by PostgreSQL ({PersistenceErrors.Postgres(e)?.SqlState}).", e);
                await Task.Delay(Backoff(retry.BaseDelay, attempt), time, ct);
            }
        }
    }

    private static TimeSpan Backoff(TimeSpan baseDelay, int attempt) =>
        baseDelay * Math.Pow(Growth, attempt - 1) * (0.5 + Random.Shared.NextDouble());
}
