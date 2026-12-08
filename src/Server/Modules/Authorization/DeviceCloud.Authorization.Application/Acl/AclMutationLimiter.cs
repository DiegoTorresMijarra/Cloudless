using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;

namespace DeviceCloud.Authorization.Application.Acl;

/// <summary>
/// In-process limiter of the ACL mutations (SetAce, RemoveAce, SetInheritance; authorization.md 7.10, issue 0097): at most
/// <c>MaxConcurrentAclMutations</c> run at once; whoever waits longer than <c>AclMutationQueueTimeout</c> gets <see cref="AuthorizationBusyException"/>
/// (503 <c>authorization_busy</c> with <c>Retry-After</c>). It is a singleton; the size is read from the settings on first use.
/// </summary>
public sealed class AclMutationLimiter(IAuthorizationSettings settings)
{
    private readonly Lazy<SemaphoreSlim> semaphore = new(() => new SemaphoreSlim(Math.Max(1, settings.Current.MaxConcurrentAclMutations)));
    private int waiting;

    /// <summary>Mutations queued for a slot right now (for tests and diagnostics).</summary>
    public int Waiting => Volatile.Read(ref waiting);

    /// <summary>Takes a slot before the transaction opens; dispose the result to release it.</summary>
    public async Task<IDisposable> AcquireAsync(CancellationToken ct)
    {
        var timeout = settings.Current.AclMutationQueueTimeout;
        Interlocked.Increment(ref waiting);
        try
        {
            if (!await semaphore.Value.WaitAsync(timeout, ct))
                throw new AuthorizationBusyException($"More than {settings.Current.MaxConcurrentAclMutations} ACL mutations are running.", null, TimeSpan.FromSeconds(1));
        }
        finally
        {
            Interlocked.Decrement(ref waiting);
        }
        return new Slot(semaphore.Value);
    }

    private sealed class Slot(SemaphoreSlim owner) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
                owner.Release();
        }
    }
}
