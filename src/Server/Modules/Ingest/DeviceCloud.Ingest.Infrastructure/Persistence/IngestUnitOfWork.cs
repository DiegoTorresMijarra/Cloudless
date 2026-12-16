using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Ports;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Ingest.Infrastructure;

/// <summary>
/// <see cref="IIngestUnitOfWork"/> over the scoped <see cref="IngestDbContext"/> (ingest.md 6.6): one short transaction, repeated from
/// scratch on deadlock (<c>40P01</c>) or serialization failure (<c>40001</c>) with exponential waits and jitter.
/// </summary>
internal sealed class IngestUnitOfWork(IngestDbContext db, IIngestSettings settings, TimeProvider time) : IIngestUnitOfWork
{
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
                await tx.CommitAsync(ct);
                return result;
            }
            catch (Exception e)
            {
                db.ChangeTracker.Clear();
                if (!PersistenceErrors.IsRetryable(e) || ct.IsCancellationRequested)
                    throw;
                if (attempt >= attempts)
                    throw new IngestBusyException(
                        $"The transaction was aborted {attempts} time(s) by PostgreSQL ({PersistenceErrors.Postgres(e)?.SqlState}).", e);
                await Task.Delay(Backoff(retry.BaseDelay, attempt), time, ct);
            }
        }
    }

    private static TimeSpan Backoff(TimeSpan baseDelay, int attempt) =>
        baseDelay * Math.Pow(Growth, attempt - 1) * (0.5 + Random.Shared.NextDouble());
}
