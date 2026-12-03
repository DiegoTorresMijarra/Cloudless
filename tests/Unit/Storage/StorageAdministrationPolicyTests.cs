using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0049 (storage.md 5.1): the global operations need an interactive Session; superadmin over everything, admin over themselves and users.</summary>
public class StorageAdministrationPolicyTests
{
    private static CurrentPrincipal Principal(GlobalRole role, PrincipalType type = PrincipalType.User, SessionKind? kind = SessionKind.Pwa, Guid? user = null)
    {
        var id = user ?? Guid.NewGuid();
        return new CurrentPrincipal(type, id, id, role, null, Guid.NewGuid(), type == PrincipalType.Token ? null : kind);
    }

    [Theory]
    [InlineData(GlobalRole.User)]
    [InlineData(GlobalRole.Admin)]
    [InlineData(GlobalRole.Superadmin)]
    public void The_superadmin_manages_everything_and_the_others_what_their_role_allows(GlobalRole target)
    {
        Assert.Equal(ManagementDecision.Allowed, StorageAdministrationPolicy.Evaluate(Principal(GlobalRole.Superadmin), Guid.NewGuid(), target));
        Assert.Equal(target == GlobalRole.User ? ManagementDecision.Allowed : ManagementDecision.NotManageable,
            StorageAdministrationPolicy.Evaluate(Principal(GlobalRole.Admin), Guid.NewGuid(), target));
        Assert.Equal(ManagementDecision.NotManageable, StorageAdministrationPolicy.Evaluate(Principal(GlobalRole.User), Guid.NewGuid(), target));
    }

    [Fact]
    public void An_admin_manages_their_own_Spaces_but_not_those_of_another_admin()
    {
        var admin = Principal(GlobalRole.Admin);

        Assert.Equal(ManagementDecision.Allowed, StorageAdministrationPolicy.Evaluate(admin, admin.UserId, GlobalRole.Admin));
        Assert.Equal(ManagementDecision.NotManageable, StorageAdministrationPolicy.Evaluate(admin, Guid.NewGuid(), GlobalRole.Admin));
    }

    [Fact]
    public void A_user_manages_nothing_not_even_their_own()
    {
        var user = Principal(GlobalRole.User);

        Assert.Equal(ManagementDecision.NotManageable, StorageAdministrationPolicy.Evaluate(user, user.UserId, GlobalRole.User));
    }

    [Theory]
    [InlineData(PrincipalType.Token)]
    [InlineData(PrincipalType.Device)]
    public void A_Token_or_a_Device_needs_an_interactive_session_even_for_a_superadmin(PrincipalType type)
    {
        var principal = Principal(GlobalRole.Superadmin, type, SessionKind.Device);

        Assert.Equal(ManagementDecision.InteractiveSessionRequired, StorageAdministrationPolicy.Evaluate(principal, Guid.NewGuid(), GlobalRole.User));
    }

    [Fact]
    public void An_OAuth_client_needs_an_interactive_session()
    {
        var principal = Principal(GlobalRole.Superadmin, kind: SessionKind.OAuthClient);

        Assert.Equal(ManagementDecision.InteractiveSessionRequired, StorageAdministrationPolicy.Evaluate(principal, Guid.NewGuid(), GlobalRole.User));
    }

    [Theory]
    [InlineData(ManagementDecision.NotManageable, true, "space_not_manageable")]
    [InlineData(ManagementDecision.NotManageable, false, "user_not_manageable")]
    [InlineData(ManagementDecision.InteractiveSessionRequired, true, "interactive_session_required")]
    [InlineData(ManagementDecision.InteractiveSessionRequired, false, "interactive_session_required")]
    public void The_error_code_depends_on_what_is_managed(ManagementDecision decision, bool space, string code) =>
        Assert.Equal(code, StorageAdministrationPolicy.ErrorCode(decision, space));
}
