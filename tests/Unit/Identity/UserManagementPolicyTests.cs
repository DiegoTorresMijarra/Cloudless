using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using DeviceCloud.Identity.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

public class UserManagementPolicyTests
{
    private const string NotManageable = IdentityErrorCodes.UserNotManageable;
    private static readonly UserId ActorId = UserId.New();
    private static readonly UserId OtherId = UserId.New();

    private static PolicyDecision Eval(GlobalRole actor, GlobalRole target, UserOperation op, bool self = false,
        int superadmins = 3, UserStatus status = UserStatus.Active, GlobalRole? newRole = null) =>
        UserManagementPolicy.Evaluate(
            new UserManagementActor(ActorId, actor),
            new UserManagementTarget(self ? ActorId : OtherId, target, status),
            op, superadmins, newRole);

    // Issue 0080: tabla de verdad actor x objetivo x operación x asignado
    public static TheoryData<GlobalRole, GlobalRole, UserOperation, bool, bool> AssignmentTruthTable()
    {
        var data = new TheoryData<GlobalRole, GlobalRole, UserOperation, bool, bool>();
        foreach (var op in Enum.GetValues<UserOperation>().Where(o => o != UserOperation.ChangeRole))
            foreach (var assigned in new[] { true, false })
            {
                // Admin over a user: only if assigned. Over an admin or a superadmin: never (assignment is inert).
                data.Add(GlobalRole.Admin, GlobalRole.User, op, assigned, assigned);
                data.Add(GlobalRole.Admin, GlobalRole.Admin, op, assigned, false);
                data.Add(GlobalRole.Admin, GlobalRole.Superadmin, op, assigned, false);
                // Superadmin never depends on the assignment.
                data.Add(GlobalRole.Superadmin, GlobalRole.User, op, assigned, true);
            }
        return data;
    }

    [Theory]
    [MemberData(nameof(AssignmentTruthTable))]
    public void An_admin_manages_a_user_only_if_assigned_and_a_superadmin_always(
        GlobalRole actor, GlobalRole target, UserOperation op, bool assigned, bool allowed)
    {
        var decision = UserManagementPolicy.Evaluate(
            new UserManagementActor(ActorId, actor), new UserManagementTarget(OtherId, target, UserStatus.Active), op, 3, null, assigned);

        Assert.Equal(allowed, decision.DeniedCode is null);
        if (!allowed) Assert.Equal(NotManageable, decision.DeniedCode);
    }

    [Fact]
    public void Viewing_oneself_is_allowed_even_if_the_admin_has_no_assignment_over_the_self()
    {
        var decision = UserManagementPolicy.Evaluate(
            new UserManagementActor(ActorId, GlobalRole.Admin), new UserManagementTarget(ActorId, GlobalRole.Admin, UserStatus.Active), UserOperation.View, 3, null, false);

        Assert.Null(decision.DeniedCode);
    }

    // Escenario: permiso denegado en la política de gestión
    [Fact]
    public void Admin_cannot_deactivate_another_admin()
    {
        var decision = Eval(GlobalRole.Admin, GlobalRole.Admin, UserOperation.Deactivate);
        Assert.Equal(NotManageable, decision.DeniedCode);
    }

    // Escenario: último superadmin
    [Theory]
    [InlineData(UserOperation.Deactivate, null)]
    [InlineData(UserOperation.ChangeRole, GlobalRole.Admin)]
    [InlineData(UserOperation.ChangeRole, GlobalRole.User)]
    public void The_last_active_superadmin_cannot_be_demoted_or_deactivated(UserOperation op, GlobalRole? newRole)
    {
        // Another actor on the last superadmin: last_superadmin (the self-rules do not apply).
        Assert.Equal(IdentityErrorCodes.LastSuperadmin,
            Eval(GlobalRole.Superadmin, GlobalRole.Superadmin, op, superadmins: 1, newRole: newRole).DeniedCode);
    }

    // The sole superadmin acting on themselves: the self-rules come before last_superadmin (user decision).
    [Theory]
    [InlineData(UserOperation.Deactivate, null, IdentityErrorCodes.CannotDeactivateSelf)]
    [InlineData(UserOperation.ChangeRole, GlobalRole.Admin, IdentityErrorCodes.CannotChangeOwnRole)]
    [InlineData(UserOperation.ChangeRole, GlobalRole.User, IdentityErrorCodes.CannotChangeOwnRole)]
    public void The_sole_superadmin_acting_on_themselves_hits_the_self_rule_first(UserOperation op, GlobalRole? newRole, string code)
    {
        Assert.Equal(code, Eval(GlobalRole.Superadmin, GlobalRole.Superadmin, op, self: true, superadmins: 1, newRole: newRole).DeniedCode);
    }

    [Fact]
    public void With_two_superadmins_one_can_be_deactivated_by_the_other_but_not_by_themselves()
    {
        Assert.True(Eval(GlobalRole.Superadmin, GlobalRole.Superadmin, UserOperation.Deactivate, superadmins: 2).IsAllowed);
        Assert.Equal(IdentityErrorCodes.CannotDeactivateSelf,
            Eval(GlobalRole.Superadmin, GlobalRole.Superadmin, UserOperation.Deactivate, self: true, superadmins: 2).DeniedCode);
        Assert.Equal(IdentityErrorCodes.CannotChangeOwnRole,
            Eval(GlobalRole.Superadmin, GlobalRole.Superadmin, UserOperation.ChangeRole, self: true, superadmins: 2,
                newRole: GlobalRole.Admin).DeniedCode);
    }

    [Fact]
    public void A_deactivated_superadmin_is_not_the_last_one()
    {
        Assert.True(Eval(GlobalRole.Superadmin, GlobalRole.Superadmin, UserOperation.Reactivate, superadmins: 1,
            status: UserStatus.Deactivated).IsAllowed);
        Assert.True(Eval(GlobalRole.Superadmin, GlobalRole.Superadmin, UserOperation.ChangeRole, superadmins: 1,
            status: UserStatus.Deactivated, newRole: GlobalRole.User).IsAllowed);
    }

    [Fact]
    public void Superadmin_can_promote_to_superadmin_and_keeping_the_role_never_leaves_none()
    {
        Assert.True(Eval(GlobalRole.Superadmin, GlobalRole.User, UserOperation.ChangeRole, newRole: GlobalRole.Superadmin).IsAllowed);
        Assert.True(Eval(GlobalRole.Superadmin, GlobalRole.Superadmin, UserOperation.ChangeRole, superadmins: 1,
            newRole: GlobalRole.Superadmin).IsAllowed);
    }

    [Fact]
    public void Change_role_requires_the_new_role()
    {
        Assert.Throws<ArgumentException>(() => Eval(GlobalRole.Superadmin, GlobalRole.User, UserOperation.ChangeRole));
    }

    // Tabla de verdad completa: actor x objetivo x operación (objetivo distinto del actor, Active, 3 superadmins)
    public static TheoryData<GlobalRole, GlobalRole, UserOperation, string?> Truth()
    {
        var data = new TheoryData<GlobalRole, GlobalRole, UserOperation, string?>();
        foreach (var actor in Enum.GetValues<GlobalRole>())
        foreach (var target in Enum.GetValues<GlobalRole>())
        foreach (var op in Enum.GetValues<UserOperation>())
        {
            var allowed = actor switch
            {
                GlobalRole.Superadmin => true,
                GlobalRole.Admin => target == GlobalRole.User && op != UserOperation.ChangeRole,
                _ => false,
            };
            data.Add(actor, target, op, allowed ? null : NotManageable);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Truth))]
    public void Truth_table_for_a_different_target(GlobalRole actor, GlobalRole target, UserOperation op, string? denied)
    {
        // ChangeRole to User never demotes a superadmin below the minimum here (3 active superadmins).
        var decision = Eval(actor, target, op, newRole: GlobalRole.User);
        Assert.Equal(denied, decision.DeniedCode);
    }

    [Theory]
    [InlineData(GlobalRole.Superadmin)]
    [InlineData(GlobalRole.Admin)]
    [InlineData(GlobalRole.User)]
    public void Everyone_can_update_their_own_profile(GlobalRole role)
    {
        Assert.True(Eval(role, role, UserOperation.UpdateProfile, self: true).IsAllowed);
    }

    [Theory]
    [InlineData(GlobalRole.Admin, UserOperation.Unlock)]
    [InlineData(GlobalRole.Admin, UserOperation.IssuePasswordReset)]
    [InlineData(GlobalRole.User, UserOperation.Unlock)]
    [InlineData(GlobalRole.User, UserOperation.Reactivate)]
    public void Non_superadmins_cannot_manage_themselves_beyond_the_profile(GlobalRole role, UserOperation op)
    {
        Assert.Equal(NotManageable, Eval(role, role, op, self: true).DeniedCode);
    }

    [Theory]
    [InlineData(GlobalRole.Admin, UserOperation.Deactivate, IdentityErrorCodes.CannotDeactivateSelf)]
    [InlineData(GlobalRole.User, UserOperation.ChangeRole, IdentityErrorCodes.CannotChangeOwnRole)]
    public void Self_protection_wins_over_manageability(GlobalRole role, UserOperation op, string code)
    {
        Assert.Equal(code, Eval(role, role, op, self: true, newRole: GlobalRole.Admin).DeniedCode);
    }

    [Theory]
    [InlineData(GlobalRole.Superadmin, GlobalRole.Superadmin, true)]
    [InlineData(GlobalRole.Superadmin, GlobalRole.Admin, true)]
    [InlineData(GlobalRole.Superadmin, GlobalRole.User, true)]
    [InlineData(GlobalRole.Admin, GlobalRole.User, true)]
    [InlineData(GlobalRole.Admin, GlobalRole.Admin, false)]
    [InlineData(GlobalRole.Admin, GlobalRole.Superadmin, false)]
    [InlineData(GlobalRole.User, GlobalRole.User, false)]
    public void Creation_rules(GlobalRole actor, GlobalRole newUser, bool allowed)
    {
        var decision = UserManagementPolicy.EvaluateCreate(actor, newUser);
        Assert.Equal(allowed, decision.IsAllowed);
        if (!allowed) Assert.Equal(IdentityErrorCodes.RoleNotAssignable, decision.DeniedCode);
    }
}
