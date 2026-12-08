using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Storage-only compositions have no Authorization module: the administration scope allows everything (issue 0081). Tests of the scope itself use the full Host.</summary>
internal sealed class AllowAllAdministrationScope : IAdministrationScope
{
    public Task<bool> CanAdministerSpaceAsync(CurrentPrincipal principal, Guid spaceId, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanManageUserAsync(CurrentPrincipal principal, Guid userId, CancellationToken ct) => Task.FromResult(true);
    public Task<AdministrationScopeSnapshot> GetScopeAsync(Guid adminUserId, CancellationToken ct) => Task.FromResult(AdministrationScopeSnapshot.Empty);
}
