using System.Data;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>Transaction helpers shared by the repositories.</summary>
internal static class Transactions
{
    /// <summary>Runs <paramref name="body"/> in the open transaction, or in a short one of its own when there is none.</summary>
    public static async Task<T> AtomicAsync<T>(StorageDbContext db, Func<Task<T>> body, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await body();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var result = await body();
        ct.ThrowIfCancellationRequested();
        await tx.CommitAsync(CancellationToken.None); // a cancelled COMMIT has an unknown outcome
        return result;
    }

    public static async Task AtomicAsync(StorageDbContext db, Func<Task> body, CancellationToken ct) =>
        await AtomicAsync(db, async () =>
        {
            await body();
            return 0;
        }, ct);

    /// <summary>A lock only means something inside a transaction: outside one it would be released at once.</summary>
    public static void RequireTransaction(StorageDbContext db, string operation)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException($"{operation} takes locks that last until the end of the transaction: call it inside IStorageUnitOfWork.ExecuteAsync.");
    }
}

/// <summary>
/// <see cref="IStorageUnitOfWork"/> over the scoped <see cref="StorageDbContext"/> (storage.md section 6.4): one transaction, repeated
/// from scratch on deadlock (<c>40P01</c>) or serialization failure (<c>40001</c>) with exponential waits and jitter.
/// </summary>
internal sealed class StorageUnitOfWork(StorageDbContext db, IStorageSettings settings, TimeProvider time) : IStorageUnitOfWork, IStorageReadSnapshot
{
    /// <summary>Each wait is this many times longer than the previous one (about 50 ms and 200 ms with the defaults).</summary>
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
                await db.SaveChangesAsync(ct);
                // Last moment at which a cancellation can still save nothing. A COMMIT cancelled half way has an unknown outcome, so it is not.
                ct.ThrowIfCancellationRequested();
                await tx.CommitAsync(CancellationToken.None);
                return result;
            }
            catch (Exception e)
            {
                // The transaction was disposed (rolled back) by the await using: what the failed attempt had read or added is gone from
                // the database, so the context must forget it too (a phantom Added row would be inserted again by the next attempt).
                db.ChangeTracker.Clear();
                if (!PersistenceErrors.IsRetryable(e) || ct.IsCancellationRequested)
                    throw;
                if (attempt >= attempts)
                    throw new StorageBusyException(
                        $"The transaction was aborted {attempts} time(s) by PostgreSQL ({PersistenceErrors.Postgres(e)?.SqlState}).", e);
                await Task.Delay(Backoff(retry.BaseDelay, attempt), time, ct);
            }
        }
    }

    public async Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var result = await work(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<T> WithSavepointAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction
                 ?? throw new InvalidOperationException("A savepoint needs an open transaction: call it inside IStorageUnitOfWork.ExecuteAsync.");
        var name = $"sp_{Guid.NewGuid():N}";
        await tx.CreateSavepointAsync(name, ct);
        T result;
        try
        {
            result = await work(ct);
        }
        catch
        {
            db.ChangeTracker.Clear();
            try
            {
                await tx.RollbackToSavepointAsync(name, CancellationToken.None);
            }
            catch
            {
                // The connection is gone or the transaction is already finished: the original exception is the one that matters.
            }
            throw;
        }
        await tx.ReleaseSavepointAsync(name, ct);
        return result;
    }

    private static TimeSpan Backoff(TimeSpan baseDelay, int attempt)
    {
        var jitter = 0.5 + Random.Shared.NextDouble(); // 0.5 .. 1.5
        return baseDelay * Math.Pow(Growth, attempt - 1) * jitter;
    }
}
