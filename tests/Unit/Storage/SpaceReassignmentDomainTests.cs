using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0069: the domain rule of <see cref="Space.ReassignFromDeactivatedOwner"/>.</summary>
public class SpaceReassignmentDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static Space NewSpace(SpaceKind kind, UserId owner, SpaceState state = SpaceState.Active)
    {
        var (space, _) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Viajes"), kind, owner, null, null, 30, Now);
        space.MarkOwnerInactive(Now);
        return state == SpaceState.Active
            ? space
            : Space.Rehydrate(space.Id, space.Name, space.Kind, space.OwnerUserId, null, space.RootNodeId, null, 30, space.Versioning, state, space.OwnerInactiveSince, Now, Now);
    }

    [Fact]
    public void A_Space_being_deleted_is_not_reassigned()
    {
        var owner = new UserId(Guid.NewGuid());
        var space = NewSpace(SpaceKind.Shared, owner, SpaceState.Deleting);

        var e = Assert.Throws<StorageDomainException>(() => space.ReassignFromDeactivatedOwner(new UserId(Guid.NewGuid()), Now));

        Assert.Equal("space_deleting", e.Code);
        Assert.Equal(owner, space.OwnerUserId);
    }

    [Fact]
    public void Reassigning_to_the_current_owner_changes_nothing()
    {
        var owner = new UserId(Guid.NewGuid());
        var space = NewSpace(SpaceKind.Personal, owner);

        space.ReassignFromDeactivatedOwner(owner, Now.AddHours(1));

        Assert.Equal(SpaceKind.Personal, space.Kind);
        Assert.NotNull(space.OwnerInactiveSince);
        Assert.Equal(Now, space.UpdatedAt);
    }

    [Fact]
    public void A_personal_Space_becomes_shared_and_the_mark_is_cleared()
    {
        var space = NewSpace(SpaceKind.Personal, new UserId(Guid.NewGuid()));
        var target = new UserId(Guid.NewGuid());

        space.ReassignFromDeactivatedOwner(target, Now.AddHours(1));

        Assert.Equal(SpaceKind.Shared, space.Kind);
        Assert.Equal(target, space.OwnerUserId);
        Assert.Null(space.OwnerInactiveSince);
    }
}
