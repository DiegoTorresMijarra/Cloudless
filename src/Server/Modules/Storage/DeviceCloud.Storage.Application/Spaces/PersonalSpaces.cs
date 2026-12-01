using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Spaces;

/// <summary>
/// The personal Space of every user (issue 0051, storage.md 2.1). <see cref="EnsureAsync"/> is idempotent; <see cref="ReconcileAsync"/>
/// repairs lost <c>UserCreated</c> events (it runs at Host start; periodic scheduling is issue 0060).
/// </summary>
public sealed class PersonalSpaces(
    ISpaceRepository spaces,
    IStorageUnitOfWork unitOfWork,
    IUsageCounterStore usage,
    IUserQuotaRepository userQuotas,
    IIdentityQueries identity,
    IStorageSettings settings,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    private const int PageSize = 100;

    /// <summary>The personal Space of the user, created if missing. Null if the user does not exist.</summary>
    public async Task<Space?> EnsureAsync(Guid userId, CancellationToken ct)
    {
        var user = await identity.GetUserSummaryAsync(userId, ct);
        return user is null ? null : (await EnsureCoreAsync(user, ct)).Space;
    }

    /// <summary>Creates the missing personal Space of every Active or PendingActivation user. Returns how many it created.</summary>
    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        var created = 0;
        for (var skip = 0; ; skip += PageSize)
        {
            var page = await identity.ListUsersAsync(new IdentityUserFilter(Skip: skip, Take: PageSize), ct);
            foreach (var listed in page)
            {
                if (listed.Status == IdentityUserStatus.Deactivated || await spaces.FindPersonalAsync(new UserId(listed.Id), ct) is not null)
                    continue;
                // The listing may be stale: a user deactivated meanwhile must not get a Space.
                var fresh = await identity.GetUserSummaryAsync(listed.Id, ct);
                if (fresh is null or { Status: IdentityUserStatus.Deactivated })
                    continue;
                if ((await EnsureCoreAsync(fresh, ct)).Created)
                    created++;
            }
            if (page.Count < PageSize)
                return created;
        }
    }

    /// <summary><c>Created</c> is false when the Space already existed or another writer created it first.</summary>
    private async Task<(Space Space, bool Created)> EnsureCoreAsync(IdentityUserSummary user, CancellationToken ct)
    {
        var owner = new UserId(user.Id);
        if (await spaces.FindPersonalAsync(owner, ct) is { } existing)
            return (existing, false);

        var current = settings.Current;
        foreach (var candidate in Candidates(user.UserName))
        {
            var name = NodeName.Create(candidate);
            if (await spaces.NameExistsAsync(name.NormalizedName, ct))
                continue;
            var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), name, SpaceKind.Personal, owner, null, null, current.DefaultTrashDays,
                time.GetUtcNow(), current.DefaultVersioning.ToPolicy());
            try
            {
                await unitOfWork.ExecuteAsync<int>(async token =>
                {
                    await spaces.AddAsync(space, root, token);
                    await usage.TryAddAsync(UsageScope.ForSpace(space.Id), 0, null, token);
                    if (await userQuotas.GetAsync(owner, token) is null)
                        await userQuotas.SetAsync(new UserQuota(owner, current.DefaultUserQuotaBytes), token);
                    return 0;
                }, ct);
            }
            catch (StorageDomainException e) when (e.Code == StorageErrorCodes.SpaceNameTaken)
            {
                if (await spaces.FindPersonalAsync(owner, ct) is { } raced)
                    return (raced, false);
                continue; // another writer took the name between the check and the insert
            }
            catch (StorageUniqueViolationException)
            {
                // A concurrent event created it (unique index of the personal Space per owner).
                return (await spaces.FindPersonalAsync(owner, ct) ?? throw new InvalidOperationException("Unique violation without a personal Space."), false);
            }

            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.PersonalSpaceCreated, AuditOutcome.Succeeded,
                space.RootNodeId.Value, space.Id.Value, new Dictionary<string, string> { ["owner"] = user.Id.ToString(), ["name"] = space.Name.Value }, null), ct);
            await events.PublishAsync(new SpaceCreated(space.Id.Value, space.RootNodeId.Value, user.Id, "personal"), ct);
            return (space, true);
        }
        throw new InvalidOperationException("No free name for the personal Space.");
    }

    /// <summary><c>name</c>, <c>name-personal</c>, <c>name-personal-2</c>, <c>name-personal-3</c>... (the first free one wins).</summary>
    private static IEnumerable<string> Candidates(string userName)
    {
        yield return userName;
        yield return $"{userName}-personal";
        for (var i = 2; i < 10_000; i++)
            yield return $"{userName}-personal-{i}";
    }
}

/// <summary>Creates the personal Space when Identity publishes <see cref="UserCreated"/>. Idempotent: a duplicated event changes nothing.</summary>
public sealed class UserCreatedHandler(PersonalSpaces personalSpaces) : IIdentityEventHandler<UserCreated>
{
    public async Task HandleAsync(UserCreated @event, CancellationToken ct) => await personalSpaces.EnsureAsync(@event.UserId, ct);
}
