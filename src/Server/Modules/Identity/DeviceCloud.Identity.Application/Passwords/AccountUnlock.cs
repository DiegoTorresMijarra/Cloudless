using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Passwords;

/// <summary>
/// The single unlocking operation of Identity (issue 0040): ends the lockout and resets the failure counter with one atomic update
/// (<see cref="IUserLockoutStore.UnlockAsync"/>, final review of E1), so it never conflicts with a concurrent failed login.
/// <see cref="UnlockUser"/> (administration) and <see cref="Recovery.RecoverAccess"/> (out-of-band recovery) both go through it,
/// so a later change of what "unlock" means (issue 0073) applies to both. Authorization and auditing stay with the caller.
/// </summary>
public sealed class AccountUnlock(IUserLockoutStore lockout)
{
    public Task ExecuteAsync(User user, CancellationToken ct) => lockout.UnlockAsync(user.Id, ct);
}
