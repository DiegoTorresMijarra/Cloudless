using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0080: fake <see cref="IAdministrationScope"/>. Allows everything by default (so E1 tests keep their expectations); <see cref="Restrict"/> limits the admin to the given users.</summary>
internal sealed class FakeAdministrationScope : IAdministrationScope
{
    private HashSet<Guid>? _managed;
    private HashSet<Guid>? _spaces;

    public List<Guid> Asked { get; } = [];

    public void Restrict(params Guid[] managedUserIds) => _managed = [.. managedUserIds];

    /// <summary>Issue 0082: limits the admin to the given Spaces (without calling it, every Space is administrable).</summary>
    public void RestrictSpaces(params Guid[] administrableSpaceIds) => _spaces = [.. administrableSpaceIds];

    public Task<bool> CanAdministerSpaceAsync(CurrentPrincipal principal, Guid spaceId, CancellationToken ct) => Task.FromResult(_spaces is null || _spaces.Contains(spaceId));

    public Task<bool> CanManageUserAsync(CurrentPrincipal principal, Guid userId, CancellationToken ct)
    {
        Asked.Add(userId);
        return Task.FromResult(_managed is null || _managed.Contains(userId));
    }

    public Task<AdministrationScopeSnapshot> GetScopeAsync(Guid adminUserId, CancellationToken ct) =>
        Task.FromResult(new AdministrationScopeSnapshot([], _managed is null ? [] : [.. _managed]));
}
