using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0081 (authorization.md 12.2): truth table of the gate of the global Space and quota operations.</summary>
public class StorageAdministrationGateTests
{
    private static readonly Guid Assigned = Guid.NewGuid();
    private static readonly Guid Stranger = Guid.NewGuid();

    private readonly FakeAdministrationScope _scope = new();
    private readonly StorageAdministrationGate _gate;

    public StorageAdministrationGateTests()
    {
        _gate = new StorageAdministrationGate(_scope);
        _scope.Restrict(Assigned);
    }

    private static CurrentPrincipal Of(GlobalRole role, SessionKind? kind = SessionKind.Pwa, PrincipalType type = PrincipalType.User) =>
        new(type, Guid.NewGuid(), Guid.NewGuid(), role, null, Guid.NewGuid(), kind);

    [Fact]
    public async Task The_superadmin_manages_any_user_and_any_new_owner()
    {
        var root = Of(GlobalRole.Superadmin);

        Assert.Equal(ManagementDecision.Allowed, await _gate.ForUserAsync(root, Stranger, default));
        Assert.Equal(ManagementDecision.Allowed, await _gate.ForNewSpaceOwnerAsync(root, Stranger, default));
        Assert.Equal(ManagementDecision.Allowed, await _gate.ForSpaceAsync(root, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task An_admin_manages_the_assigned_users_and_may_own_a_new_Space_themselves_but_not_a_stranger()
    {
        var ana = Of(GlobalRole.Admin);

        Assert.Equal(ManagementDecision.Allowed, await _gate.ForUserAsync(ana, Assigned, default));
        Assert.Equal(ManagementDecision.NotManageable, await _gate.ForUserAsync(ana, Stranger, default));
        Assert.Equal(ManagementDecision.Allowed, await _gate.ForNewSpaceOwnerAsync(ana, Assigned, default));
        Assert.Equal(ManagementDecision.Allowed, await _gate.ForNewSpaceOwnerAsync(ana, ana.UserId, default));
        Assert.Equal(ManagementDecision.NotManageable, await _gate.ForNewSpaceOwnerAsync(ana, Stranger, default));
    }

    [Fact]
    public async Task The_scope_is_never_asked_before_the_role_and_the_Session_are_checked()
    {
        Assert.Equal(ManagementDecision.NotManageable, await _gate.ForUserAsync(Of(GlobalRole.User), Assigned, default));
        Assert.Equal(ManagementDecision.InteractiveSessionRequired, await _gate.ForUserAsync(Of(GlobalRole.Superadmin, SessionKind.OAuthClient), Assigned, default));
        Assert.Equal(ManagementDecision.InteractiveSessionRequired, await _gate.ForSpaceAsync(Of(GlobalRole.Admin, null, PrincipalType.Token), Guid.NewGuid(), default));
        Assert.Empty(_scope.Asked);
    }
}
