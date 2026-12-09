namespace DeviceCloud.Audit.Application.Ports;

/// <summary>
/// The only way to delete audit entries (authorization.md 8.5): internal to the Audit module and the retention job, never in Audit.Contracts.
/// </summary>
public interface IAuditMaintenance
{
    /// <summary>Deletes up to <paramref name="batchSize"/> entries whose <c>LastAt</c> is earlier than <paramref name="cutoff"/>; returns how many.</summary>
    Task<int> DeleteExpiredBatchAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct);
}
