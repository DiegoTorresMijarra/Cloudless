using DeviceCloud.Identity.Application.Ports;

namespace DeviceCloud.Identity.Application.Reauthentication;

/// <summary>Deletes in batches the proofs of reauthentication that expired or were consumed more than 24 hours ago (issue 0311).</summary>
public sealed class PurgeReauthenticationProofs(IReauthenticationProofRepository proofs, IIdentityMaintenanceLock passes, TimeProvider clock)
{
    public const int BatchSize = 500;

    /// <summary>How long a spent proof is kept, so the reason of a late rejection can still be told.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    /// <summary>Returns the proofs deleted, or null if another pass holds the lock.</summary>
    public async Task<int?> RunAsync(CancellationToken ct)
    {
        await using var pass = await passes.TryAcquireAsync(ct);
        if (pass is null) return null;

        var before = clock.GetUtcNow() - Retention;
        var total = 0;
        int deleted;
        do
        {
            deleted = await proofs.DeleteSpentAsync(before, BatchSize, ct);
            total += deleted;
        } while (deleted == BatchSize);
        return total;
    }
}
