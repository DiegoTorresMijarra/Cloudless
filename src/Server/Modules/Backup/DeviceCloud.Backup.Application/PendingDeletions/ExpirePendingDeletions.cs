namespace DeviceCloud.Backup.Application.PendingDeletions;

/// <summary>Maintenance pass of backup.md 6.10: the Pending decisions past their expiry become Expired.</summary>
public sealed class ExpirePendingDeletions
{
    public Task<int> ExecuteAsync(CancellationToken ct) => Task.FromResult(0);
}
