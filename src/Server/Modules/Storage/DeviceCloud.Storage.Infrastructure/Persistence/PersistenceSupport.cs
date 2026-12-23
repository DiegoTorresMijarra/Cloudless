using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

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

    /// <summary>The documented error of a violated unique constraint, or a generic one when the constraint has no code.</summary>
    public static Exception? TranslateUnique(Exception e)
    {
        if (Postgres(e) is not { SqlState: PostgresErrorCodes.UniqueViolation } pg) return null;
        return pg.ConstraintName switch
        {
            StorageDbContext.ActiveNodeNameIndex => new StorageDomainException(StorageErrorCodes.NameConflict,
                "An active Node with that name already exists in the folder."),
            StorageDbContext.DeviceRootIndex => new StorageDomainException(StorageErrorCodes.DeviceRootConflict,
                "The Device already has an active DeviceRoot in the Space."),
            StorageDbContext.SpaceNameIndex => new StorageDomainException(StorageErrorCodes.SpaceNameTaken,
                "A Space with that name already exists."),
            var other => new StorageUniqueViolationException(other ?? "unknown", e),
        };
    }

    /// <summary>Runs <paramref name="action"/> and rethrows unique violations as port exceptions.</summary>
    public static async Task<T> TranslatingAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception e) when (TranslateUnique(e) is { } translated)
        {
            throw translated;
        }
    }
}

/// <summary>
/// Test seam of the harness (issue 0044): called right after a lock is taken, so a test can pause a transaction and force an
/// interleaving. Production registers <see cref="NoStorageLockHook"/>.
/// </summary>
public interface IStorageLockHook
{
    Task AfterLockAsync(string point, string key, CancellationToken ct);
}

public static class StorageLockPoints
{
    public const string Tree = "tree";
    /// <summary>Reached BEFORE the tree lock is asked for: whatever was read without locks may go stale while paused here.</summary>
    public const string BeforeTree = "before_tree";
    /// <summary>Reached BEFORE the first Node of an ordered lock is asked for (a commit has already looked its File up).</summary>
    public const string BeforeOrderedNodes = "before_ordered_nodes";
    public const string SpaceRow = "space_row";
    public const string ParentForInsert = "parent_for_insert";
    public const string ForUpdate = "for_update";
    public const string Subtree = "subtree";
    public const string OrderedNode = "ordered_node";
    public const string PurgeBatch = "purge_batch";
    public const string Blob = "blob";
    public const string Blobs = "blobs";
    public const string Counter = "counter";
    public const string Reservation = "reservation";
}

public sealed class NoStorageLockHook : IStorageLockHook
{
    public Task AfterLockAsync(string point, string key, CancellationToken ct) => Task.CompletedTask;
}
