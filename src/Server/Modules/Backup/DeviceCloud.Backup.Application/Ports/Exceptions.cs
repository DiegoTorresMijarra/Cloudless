namespace DeviceCloud.Backup.Application.Ports;

/// <summary>The retries of <see cref="IBackupUnitOfWork"/> ran out (deadlock or serialization failure). The API answers <c>503 backup_busy</c> with <c>Retry-After</c>.</summary>
public sealed class BackupBusyException(string message, Exception? inner = null) : Exception(message, inner)
{
    public const string Code = "backup_busy";
}

/// <summary>Another writer changed the row since it was read (optimistic concurrency, <c>RowVersion</c>).</summary>
public sealed class BackupConcurrencyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A unique constraint the module does not translate into a documented result was violated.</summary>
public sealed class BackupUniqueViolationException(string constraint, Exception? inner = null)
    : Exception($"Unique constraint '{constraint}' violated.", inner)
{
    public string Constraint { get; } = constraint;
}
