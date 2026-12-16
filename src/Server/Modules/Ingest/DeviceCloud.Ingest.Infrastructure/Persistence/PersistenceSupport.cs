using DeviceCloud.Ingest.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Ingest.Infrastructure;

internal static class Transactions
{
    /// <summary>A lock only means something inside a transaction: outside one it would be released at once.</summary>
    public static void RequireTransaction(IngestDbContext db, string operation)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException($"{operation} takes locks that last until the end of the transaction: call it inside IIngestUnitOfWork.ExecuteAsync.");
    }
}

internal static class PersistenceErrors
{
    public static PostgresException? Postgres(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is PostgresException pg)
                return pg;
        return null;
    }

    public static bool IsRetryable(Exception e) =>
        Postgres(e) is { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure };

    public static bool IsUnique(Exception e, string? constraint = null) =>
        Postgres(e) is { SqlState: PostgresErrorCodes.UniqueViolation } pg && (constraint is null || pg.ConstraintName == constraint);

    public static async Task<T> TranslatingAsync<T>(IngestDbContext db, Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new IngestConcurrencyException("The row was changed by another writer.", e);
        }
        catch (Exception e) when (Postgres(e) is { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            DiscardAdded(db);
            throw new IngestUniqueViolationException(pg.ConstraintName ?? "unknown", e);
        }
    }

    public static void DiscardAdded(IngestDbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
            entry.State = EntityState.Detached;
    }
}

internal static class DbContextSaving
{
    public static Task<int> SaveTranslatedAsync(this IngestDbContext db, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(db, () => db.SaveChangesAsync(ct));
}
