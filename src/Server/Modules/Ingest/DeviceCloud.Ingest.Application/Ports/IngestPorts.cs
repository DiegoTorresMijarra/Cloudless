using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;

namespace DeviceCloud.Ingest.Application.Ports;

/// <summary>Open uploads and bytes still staged for a Device (admission limits, ingest.md 6.1).</summary>
public sealed record DeviceUploadUsage(int OpenUploads, long StagedBytes);

public sealed record OpenUploadCounts(int Backup, int Interactive);

public interface IUploadRepository
{
    Task<Upload?> GetAsync(UploadId id, CancellationToken ct);
    Task<Upload?> LockAsync(UploadId id, CancellationToken ct);
    Task<Upload?> LockByTusResourceAsync(TusResourceId id, CancellationToken ct);
    Task<IReadOnlyList<Upload>> AddManyAsync(IReadOnlyList<Upload> uploads, CancellationToken ct);
    Task UpdateAsync(Upload upload, CancellationToken ct);
    Task<int> ActivateAsync(CorrelationId correlation, QuotaReservationId? reservation, DateTimeOffset now, CancellationToken ct);
    /// <summary>Takes the transaction-scoped advisory lock of the staging admission (ingest.md 6.2 step 4, R6). Needs an open transaction.</summary>
    Task LockStagingAdmissionAsync(CancellationToken ct);
    Task<long> SumOutstandingStagingBytesAsync(CancellationToken ct);
    /// <summary>The open uploads (Receiving, Received, PendingRetry) by kind (health panel, ingest.md 12.11).</summary>
    Task<OpenUploadCounts> CountOpenByKindAsync(CancellationToken ct);
    Task<IReadOnlyList<Upload>> ListNonTerminalAsync(CorrelationId correlation, CancellationToken ct);
    Task<DeviceUploadUsage> GetDeviceUsageAsync(DeviceId device, CancellationToken ct);

    /// <summary>The same figures for the interactive uploads of a user (ingest.md 12.4).</summary>
    Task<DeviceUploadUsage> GetUserUsageAsync(UserId user, CancellationToken ct);
    /// <summary>Serializes, until the end of the transaction, the registrations of one user (the registered limit is a count).</summary>
    Task LockUserRegistrationAsync(UserId user, CancellationToken ct);
    /// <summary>Non terminal interactive uploads of the user.</summary>
    Task<int> CountOpenInteractiveAsync(UserId user, CancellationToken ct);
    /// <summary>Every upload of a run or interactive batch, terminal or not.</summary>
    Task<IReadOnlyList<Upload>> ListByCorrelationAsync(CorrelationId correlation, CancellationToken ct);
    Task<DateTimeOffset?> GetLastActivityAsync(CorrelationId correlation, CancellationToken ct);
    IAsyncEnumerable<Upload> ListInactiveAsync(DateTimeOffset lastActivityBefore, CancellationToken ct);
    IAsyncEnumerable<Upload> ListStalledFinalizationsAsync(DateTimeOffset leaseBefore, CancellationToken ct);
    /// <summary>Waiting or Ready uploads registered before <paramref name="createdBefore"/> (the forgotten grants of N8).</summary>
    IAsyncEnumerable<Upload> ListUnstartedAsync(DateTimeOffset createdBefore, CancellationToken ct);
    Task<bool> IsStagingKeyLiveAsync(StagingKey key, CancellationToken ct);
}

public interface IIngestUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

public enum IngestMaintenanceKind { ExpireUploads, CleanStaging }

public interface IIngestMaintenanceLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(IngestMaintenanceKind kind, CancellationToken ct);
}

public interface IIngestSettings
{
    IngestSettingsSnapshot Current { get; }
}

public interface IIngestEventPublisher
{
    Task PublishAsync(IIngestEvent @event, CancellationToken ct);
}

/// <summary>The retries of <see cref="IIngestUnitOfWork"/> ran out (deadlock or serialization failure). It has no public error code: the entry points (0115, 0116) map it.</summary>
public sealed class IngestBusyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Another writer changed the row since it was read (optimistic concurrency, <c>RowVersion</c>).</summary>
public sealed class IngestConcurrencyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A unique constraint the module does not translate into a documented result was violated.</summary>
public sealed class IngestUniqueViolationException(string constraint, Exception? inner = null)
    : Exception($"Unique constraint '{constraint}' violated.", inner)
{
    public string Constraint { get; } = constraint;
}
