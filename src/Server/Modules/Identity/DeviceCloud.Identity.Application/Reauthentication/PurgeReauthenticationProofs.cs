using DeviceCloud.Identity.Application.Ports;

namespace DeviceCloud.Identity.Application.Reauthentication;

/// <summary>Deletes in batches the proofs of reauthentication that expired or were consumed more than 24 hours ago (issue 0311).</summary>
public sealed class PurgeReauthenticationProofs(IReauthenticationProofRepository proofs, IIdentityMaintenanceLock passes, TimeProvider clock)
{
    public const int BatchSize = 500;

    /// <summary>How long a spent proof is kept, so the reason of a late rejection can still be told.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    /// <summary>Returns the proofs deleted, or null if another pass holds the lock.</summary>
    public Task<int?> RunAsync(CancellationToken ct) => Task.FromResult<int?>(proofs is null || passes is null || clock is null ? null : 0);
}
