using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>
/// <see cref="IUserLockoutStore"/> over the in-memory users of a test, with the rule of <see cref="User.RegisterFailedLogin"/>.
/// <see cref="BeforeNext"/> runs once just before the next operation: it simulates a concurrent request that gets there first.
/// </summary>
internal sealed class FakeLockoutStore(Func<UserId, User?> find) : IUserLockoutStore
{
    public Action? BeforeNext { get; set; }
    public List<string> Calls { get; } = [];

    private void Before(string call)
    {
        Calls.Add(call);
        var action = BeforeNext;
        BeforeNext = null;
        action?.Invoke();
    }

    public Task<FailedLoginOutcome> RegisterFailedLoginAsync(UserId id, DateTimeOffset now, TimeSpan lockoutDuration, CancellationToken ct)
    {
        Before("failed");
        if (find(id) is not { } user || user.IsLockedOut(now)) return Task.FromResult(FailedLoginOutcome.NotCounted);
        return Task.FromResult(user.RegisterFailedLogin(now, lockoutDuration) ? FailedLoginOutcome.LockedNow : FailedLoginOutcome.Counted);
    }

    public Task<bool> TryRegisterSuccessfulLoginAsync(UserId id, string expectedSecret, DateTimeOffset now, CancellationToken ct)
    {
        Before("succeeded");
        if (find(id) is not { Status: UserStatus.Active } user || user.IsLockedOut(now)) return Task.FromResult(false);
        user.RegisterSuccessfulLogin();
        return Task.FromResult(true);
    }

    public Task UnlockAsync(UserId id, CancellationToken ct)
    {
        Before("unlock");
        find(id)?.Unlock();
        return Task.CompletedTask;
    }
}
