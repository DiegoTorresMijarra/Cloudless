using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using CsCheck;
using DeviceCloud.Identity.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>
/// Issue 0026: property tests of <see cref="UserManagementPolicy"/>. A random population of users receives a random sequence of
/// role changes and deactivations by Active actors; every operation the policy accepts is applied, and after each one at least one
/// Active superadmin must remain. last_superadmin is the defense even where cannot_change_own_role already blocks the route.
/// </summary>
public sealed class UserManagementPolicyPropertyTests
{
    private sealed record Person(UserId Id, GlobalRole Role, UserStatus Status);

    private static readonly Gen<GlobalRole> Roles = Gen.Enum<GlobalRole>();
    private static readonly Gen<UserStatus> Statuses = Gen.Enum<UserStatus>();

    private static int ActiveSuperadmins(IEnumerable<Person> people) =>
        people.Count(p => p is { Role: GlobalRole.Superadmin, Status: UserStatus.Active });

    private sealed record Step(int Actor, int Target, bool IsRoleChange, GlobalRole NewRole);

    private static readonly Gen<(int Size, Step[] Steps, (GlobalRole, UserStatus)[] Initial)> Scenarios =
        Gen.Int[2, 8].SelectMany(size =>
            Gen.Select(
                Gen.Const(size),
                Gen.Select(Gen.Int[0, size - 1], Gen.Int[0, size - 1], Gen.Bool, Roles, (a, t, r, n) => new Step(a, t, r, n)).Array[1, 30],
                Gen.Select(Roles, Statuses).Array[size, size]));

    [Fact]
    public void Property_at_least_one_Active_superadmin_always_remains_after_any_sequence_of_accepted_operations()
    {
        Scenarios.Sample(s =>
        {
            var people = s.Initial.Select(i => new Person(UserId.New(), i.Item1, i.Item2)).ToList();
            if (ActiveSuperadmins(people) == 0)
                people[0] = people[0] with { Role = GlobalRole.Superadmin, Status = UserStatus.Active };

            foreach (var step in s.Steps)
            {
                var actor = people[step.Actor];
                if (actor.Status != UserStatus.Active) continue; // the use cases deny an inactive actor before the policy
                var target = people[step.Target];
                var decision = UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
                    new UserManagementTarget(target.Id, target.Role, target.Status),
                    step.IsRoleChange ? UserOperation.ChangeRole : UserOperation.Deactivate,
                    ActiveSuperadmins(people), step.IsRoleChange ? step.NewRole : null);
                if (!decision.IsAllowed) continue;

                people[step.Target] = step.IsRoleChange
                    ? target with { Role = step.NewRole }
                    : target with { Status = UserStatus.Deactivated };
                if (ActiveSuperadmins(people) < 1) return false;
            }

            return true;
        });
    }

    [Fact]
    public void Property_nobody_changes_their_own_role_and_only_a_superadmin_changes_roles()
    {
        Gen.Select(Roles, Roles, Roles, Statuses, Gen.Int[0, 5], Gen.Bool, (actorRole, targetRole, newRole, targetStatus, supers, self) =>
        {
            var actor = new UserManagementActor(UserId.New(), actorRole);
            var target = self ? new UserManagementTarget(actor.Id, actorRole, UserStatus.Active) : new UserManagementTarget(UserId.New(), targetRole, targetStatus);
            var decision = UserManagementPolicy.Evaluate(actor, target, UserOperation.ChangeRole, supers, newRole);

            if (self && decision.IsAllowed) return false;
            if (actorRole != GlobalRole.Superadmin && decision.IsAllowed) return false;
            if (decision.IsAllowed && decision.DeniedCode is not null) return false;
            return decision.IsAllowed || decision.DeniedCode is IdentityErrorCodes.LastSuperadmin or IdentityErrorCodes.CannotChangeOwnRole or IdentityErrorCodes.UserNotManageable;
        }).Sample(ok => ok);
    }
}
