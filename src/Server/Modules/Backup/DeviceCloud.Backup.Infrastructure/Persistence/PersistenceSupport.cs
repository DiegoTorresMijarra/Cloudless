using DeviceCloud.Backup.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Backup.Infrastructure;

/// <summary>Transaction helpers shared by the repositories.</summary>
internal static class Transactions
{
    /// <summary>Runs <paramref name="body"/> in the open transaction, or in a short one of its own when there is none.</summary>
    public static async Task<T> AtomicAsync<T>(BackupDbContext db, Func<Task<T>> body, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await body();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var result = await body();
        await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>A lock only means something inside a transaction: outside one it would be released at once.</summary>
    public static void RequireTransaction(BackupDbContext db, string operation)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException($"{operation} takes locks that last until the end of the transaction: call it inside IBackupUnitOfWork.ExecuteAsync.");
    }
}

/// <summary>Translation of PostgreSQL errors into the exceptions of the ports.</summary>
internal static class PersistenceErrors
{
    public static PostgresException? Postgres(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is PostgresException pg)
                return pg;
        return null;
    }

    /// <summary>Deadlock (<c>40P01</c>) or serialization failure (<c>40001</c>): the unit of work repeats the transaction.</summary>
    public static bool IsRetryable(Exception e) =>
        Postgres(e) is { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure };

    public static bool IsUnique(Exception e, string? constraint = null) =>
        Postgres(e) is { SqlState: PostgresErrorCodes.UniqueViolation } pg && (constraint is null || pg.ConstraintName == constraint);

    /// <summary>Runs <paramref name="action"/> and rethrows unique violations and stale writes as port exceptions.</summary>
    public static async Task<T> TranslatingAsync<T>(BackupDbContext db, Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new BackupConcurrencyException("The row was changed by another writer.", e);
        }
        catch (Exception e) when (Postgres(e) is { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            DiscardAdded(db);
            throw new BackupUniqueViolationException(pg.ConstraintName ?? "unknown", e);
        }
    }

    /// <summary>Forgets what a failed save had added, so a later save does not insert it again.</summary>
    public static void DiscardAdded(BackupDbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
            entry.State = EntityState.Detached;
    }
}

internal static class DbContextSaving
{
    public static Task<int> SaveTranslatedAsync(this BackupDbContext db, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(db, () => db.SaveChangesAsync(ct));
}
