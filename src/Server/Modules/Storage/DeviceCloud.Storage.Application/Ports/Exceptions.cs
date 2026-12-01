namespace DeviceCloud.Storage.Application.Ports;

/// <summary>The retries of <see cref="IStorageUnitOfWork"/> ran out (deadlock or serialization failure). The API answers <c>503 storage_busy</c> with <c>Retry-After</c>.</summary>
public sealed class StorageBusyException(string message, Exception? inner = null) : Exception(message, inner)
{
    public const string Code = "storage_busy";
}

/// <summary>Another writer changed the row since it was read (optimistic concurrency, <c>RowVersion</c>).</summary>
public sealed class StorageConcurrencyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A unique constraint the module does not translate into a documented error code was violated.</summary>
public sealed class StorageUniqueViolationException(string constraint, Exception? inner = null)
    : Exception($"Unique constraint '{constraint}' violated.", inner)
{
    public string Constraint { get; } = constraint;
}
