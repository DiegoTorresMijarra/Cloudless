using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Login;

/// <summary>Profile of the authenticated user (<c>GET /api/me</c>, userinfo). The role comes from the database, not from the token.</summary>
public sealed record CurrentUserInfo(Guid Id, string UserName, string DisplayName, string Role);

public sealed class GetCurrentUser(IUserRepository users)
{
    /// <summary>The user, or <c>null</c> when it does not exist or is not active (the caller answers 401).</summary>
    public async Task<CurrentUserInfo?> ExecuteAsync(Guid id, CancellationToken ct)
    {
        var user = await users.GetAsync(new UserId(id), ct);
        return user is { Status: UserStatus.Active }
            ? new CurrentUserInfo(user.Id.Value, user.UserName.Value, user.DisplayName, user.Role.ToString().ToLowerInvariant())
            : null;
    }
}
