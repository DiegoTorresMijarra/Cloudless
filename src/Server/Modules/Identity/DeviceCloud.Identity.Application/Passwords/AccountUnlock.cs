using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Passwords;

/// <summary>
/// The single unlocking operation of Identity (issue 0040): ends the lockout, resets the failure counter and saves the user.
/// <see cref="UnlockUser"/> (administration) and <see cref="Recovery.RecoverAccess"/> (out-of-band recovery) both go through it,
/// so a later change of what "unlock" means (issue 0073) applies to both. Authorization and auditing stay with the caller.
/// </summary>
/// <exception cref="IdentityConcurrencyException">The user changed since it was read.</exception>
public sealed class AccountUnlock(IUserRepository users)
{
    public async Task ExecuteAsync(User user, CancellationToken ct)
    {
        user.Unlock();
        await users.UpdateAsync(user, ct);
    }
}
