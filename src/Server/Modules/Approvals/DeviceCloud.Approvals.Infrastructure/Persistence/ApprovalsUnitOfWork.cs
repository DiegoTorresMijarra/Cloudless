using DeviceCloud.Approvals.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Approvals.Infrastructure;

/// <summary>
/// <see cref="IApprovalsUnitOfWork"/> over the scoped <see cref="ApprovalsDbContext"/>: one transaction, repeated from
/// scratch on deadlock or serialization failure. When the attempts run out, the PostgreSQL error goes up as it is.
/// </summary>
internal sealed class ApprovalsUnitOfWork(ApprovalsDbContext db) : IApprovalsUnitOfWork
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(50);

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work(ct); // nested: the outer unit of work owns the retry

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var result = await work(ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return result;
            }
            catch (Exception e)
            {
                // Rolled back: what the failed attempt read or added is gone, so the context forgets it too.
                db.ChangeTracker.Clear();
                if (attempt >= MaxAttempts || ct.IsCancellationRequested || !IsRetryable(e))
                    throw;
                await Task.Delay(BaseDelay * attempt * (0.5 + Random.Shared.NextDouble()), ct);
            }
        }
    }

    private static bool IsRetryable(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
                return true;
        }

        return false;
    }
}
