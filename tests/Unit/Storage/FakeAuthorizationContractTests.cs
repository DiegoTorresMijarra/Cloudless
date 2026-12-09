using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Contract.Tests.Authorization;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>
/// The shared fake of <see cref="IAuthorizationService"/> of the Storage tests (<see cref="FakeAuthorization"/>) passes the reduced contract
/// suite (issue 0092, ADR-0017): owner, Token of the owner and default deny on the root of each Space.
/// </summary>
public sealed class FakeAuthorizationContractTests : AuthorizationServiceReducedContractTests
{
    protected override Task<IAuthorizationService> CreateAsync(AuthorizationWorld world)
    {
        var spaces = new FakeSpaceRepository();
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        foreach (var (spaceId, (name, rootId)) in world.SpaceInfo)
        {
            var (space, _) = Space.Create(new SpaceId(spaceId), new NodeId(rootId), NodeName.Create(name), SpaceKind.Shared,
                new UserId(world.SpaceOwners[spaceId]), null, null, 30, now);
            spaces.Spaces[space.Id] = space;
        }

        return Task.FromResult<IAuthorizationService>(new FakeAuthorization(spaces));
    }
}
