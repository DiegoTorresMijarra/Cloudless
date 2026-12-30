using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>In-memory fakes of the ports the Space use cases (issues 0050, 0051) need.</summary>
internal sealed class FakeSpaceRepository : ISpaceRepository
{
    public Dictionary<SpaceId, Space> Spaces { get; } = [];
    public Dictionary<SpaceId, Node> Roots { get; } = [];

    /// <summary>Called before each <see cref="GetAsync"/> answers (to simulate a Space changed between a listing and its reading).</summary>
    public Action<SpaceId>? OnGet { get; set; }

    /// <summary>Returns an exception to make <see cref="UpdateAsync"/> fail for that Space (before counting the write).</summary>
    public Func<Space, Exception?>? UpdateFault { get; set; }

    public Task<Space?> GetForUpdateAsync(SpaceId id, CancellationToken ct) => GetAsync(id, ct);

    public Task<SpaceState?> LockStateSharedAsync(SpaceId id, CancellationToken ct) =>
        Task.FromResult<SpaceState?>(Spaces.TryGetValue(id, out var space) ? space.State : null);

    public Task<Space?> GetAsync(SpaceId id, CancellationToken ct)
    {
        OnGet?.Invoke(id);
        var space = Spaces.GetValueOrDefault(id);
        if (space is not null)
            _read[id] = Copy(space);
        return Task.FromResult(space);
    }

    private readonly Dictionary<SpaceId, Space> _read = [];

    private static Space Copy(Space s) => Space.Rehydrate(s.Id, s.Name, s.Kind, s.OwnerUserId, s.CreatedByUserId, s.RootNodeId, s.QuotaBytes,
        s.TrashDays, s.Versioning, s.State, s.OwnerInactiveSince, s.CreatedAt, s.UpdatedAt);

    public Task<Space?> FindPersonalAsync(UserId owner, CancellationToken ct) =>
        Task.FromResult(Spaces.Values.FirstOrDefault(s => s.Kind == SpaceKind.Personal && s.OwnerUserId == owner));

    public Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct) =>
        Task.FromResult(Spaces.Values.Any(s => s.Name.NormalizedName == normalizedName));

    public Task<IReadOnlyList<Space>> ListAsync(SpaceQuery query, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Space>>(Spaces.Values
            .Where(s => query.Owner is not { } o || s.OwnerUserId == o)
            .Where(s => query.State is not { } state || s.State == state)
            .Where(s => query.OwnerInactive is not { } inactive || (s.OwnerInactiveSince is not null) == inactive)
            .OrderBy(s => s.Name.NormalizedName).ToList());

    public Task AddAsync(Space space, Node root, CancellationToken ct)
    {
        if (Spaces.Values.Any(s => s.Name.NormalizedName == space.Name.NormalizedName))
            throw new StorageDomainException(StorageErrorCodes.SpaceNameTaken);
        Spaces[space.Id] = space;
        Roots[space.Id] = root;
        return Task.CompletedTask;
    }

    /// <summary>How many times <see cref="UpdateAsync"/> was called (a use case with nothing to change must not write).</summary>
    public int Updates { get; private set; }

    public Task UpdateAsync(Space space, CancellationToken ct)
    {
        if (UpdateFault?.Invoke(space) is { } fault)
        {
            // A failed write persists nothing: the next reading sees the state this writer read (a new instance, like the real repository).
            if (_read.TryGetValue(space.Id, out var before))
                Spaces[space.Id] = before;
            throw fault;
        }
        Updates++;
        Spaces[space.Id] = space;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(SpaceId id, CancellationToken ct)
    {
        Spaces.Remove(id);
        return Task.CompletedTask;
    }
}

internal sealed class FakeUnitOfWork : IStorageUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);

    /// <summary>How many savepoints were rolled back (the work threw).</summary>
    public int SavepointRollbacks { get; private set; }

    /// <summary>When set, a rolled-back savepoint also restores these counters (a real rollback undoes their UPDATEs).</summary>
    public FakeUsageCounters? Counters { get; set; }

    public async Task<T> WithSavepointAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var used = Counters is null ? null : new Dictionary<UsageScope, long>(Counters.Used);
        var warned = Counters is null ? null : new Dictionary<UsageScope, int?>(Counters.Warned);
        var reserved = Counters is null ? null : new Dictionary<UsageScope, long>(Counters.Reserved);
        try
        {
            return await work(ct);
        }
        catch
        {
            if (Counters is not null)
            {
                Counters.Used.Clear();
                foreach (var (k, v) in used!) Counters.Used[k] = v;
                Counters.Warned.Clear();
                foreach (var (k, v) in warned!) Counters.Warned[k] = v;
                Counters.Reserved.Clear();
                foreach (var (k, v) in reserved!) Counters.Reserved[k] = v;
            }
            SavepointRollbacks++;
            throw;
        }
    }
}

internal sealed class FakeUsageCounters : IUsageCounterStore
{
    public Dictionary<UsageScope, long> Used { get; } = [];
    public Dictionary<UsageScope, int?> Warned { get; } = [];

    /// <summary>The <c>ReservedBytes</c> of each counter (0101).</summary>
    public Dictionary<UsageScope, long> Reserved { get; } = [];

    /// <summary>What <see cref="RecomputeAsync"/> finds as the real sum (the scope keeps its stored value if absent).</summary>
    public Dictionary<UsageScope, long> Real { get; } = [];

    /// <summary>Makes <see cref="RecomputeAsync"/> fail for that scope.</summary>
    public Dictionary<UsageScope, Exception> RecomputeFaults { get; } = [];

    /// <summary>Makes <see cref="SetWarnedAsync"/> fail.</summary>
    public Exception? SetWarnedFault { get; set; }

    public Task<UsageSnapshot> GetAsync(UsageScope scope, CancellationToken ct) =>
        Task.FromResult(new UsageSnapshot(scope, Used.GetValueOrDefault(scope), Warned.GetValueOrDefault(scope), Reserved.GetValueOrDefault(scope)));

    public Task<UsageChange> TryAddAsync(UsageScope scope, long delta, long? quota, CancellationToken ct)
    {
        Log.Add($"counter:{scope.Type}:{scope.Id:D}:{delta}");
        var before = Used.GetValueOrDefault(scope);
        if (delta > 0 && quota is { } q && before + Reserved.GetValueOrDefault(scope) + delta > q)
            return Task.FromResult(new UsageChange(scope, true, before, before));
        Used[scope] = Math.Max(0, before + delta);
        return Task.FromResult(new UsageChange(scope, false, before, Used[scope]));
    }

    public List<string> Log { get; set; } = [];

    public Task<UsageChange> TryAddAsync(UsageScope scope, long delta, long? quota, long consumedReserved, CancellationToken ct)
    {
        if (consumedReserved <= 0) return TryAddAsync(scope, delta, quota, ct);
        Log.Add($"counter:{scope.Type}:{scope.Id:D}:{delta}:consumed={consumedReserved}");
        var before = Used.GetValueOrDefault(scope);
        var reserved = Math.Max(0, Reserved.GetValueOrDefault(scope) - consumedReserved);
        var excess = delta - consumedReserved;
        if (quota is { } q && excess > 0 && before + Reserved.GetValueOrDefault(scope) + excess > q)
            return Task.FromResult(new UsageChange(scope, true, before, before));
        Used[scope] = Math.Max(0, before + delta);
        Reserved[scope] = reserved;
        return Task.FromResult(new UsageChange(scope, false, before, Used[scope]));
    }

    public Task LockAsync(IReadOnlyList<UsageScope> scopes, bool createMissing, CancellationToken ct)
    {
        foreach (var scope in scopes)
            Log.Add($"lock:{scope.Type}:{scope.Id:D}");
        return Task.CompletedTask;
    }

    public Task AdjustReservedAsync(UsageScope scope, long delta, CancellationToken ct)
    {
        Reserved[scope] = Math.Max(0, Reserved.GetValueOrDefault(scope) + delta);
        return Task.CompletedTask;
    }

    public Task<UsageChange> SubtractAsync(UsageScope scope, long delta, CancellationToken ct)
    {
        var before = Used.GetValueOrDefault(scope);
        Used[scope] = Math.Max(0, before - delta);
        return Task.FromResult(new UsageChange(scope, false, before, Used[scope]));
    }

    public Task<bool> SetWarnedAsync(UsageScope scope, int? threshold, CancellationToken ct)
    {
        if (SetWarnedFault is not null)
            throw SetWarnedFault;
        if (Warned.GetValueOrDefault(scope) == threshold)
            return Task.FromResult(false);
        Warned[scope] = threshold;
        return Task.FromResult(true);
    }

    public Task<long> RecomputeAsync(UsageScope scope, CancellationToken ct)
    {
        if (RecomputeFaults.TryGetValue(scope, out var fault))
            throw fault;
        var stored = Used.GetValueOrDefault(scope);
        var actual = Real.GetValueOrDefault(scope, stored);
        Used[scope] = actual;
        return Task.FromResult(actual - stored);
    }

    public Task<long> RecomputeReservedAsync(UsageScope scope, CancellationToken ct) => Task.FromResult(0L);

    public Task<IReadOnlyList<UsageScope>> ListScopesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<UsageScope>>(Used.Keys.Concat(Real.Keys).Distinct().OrderBy(s => s.Type).ThenBy(s => s.Id).ToList());
}

internal sealed class FakeUserQuotas : IUserQuotaRepository
{
    public Dictionary<UserId, UserQuota> Quotas { get; } = [];
    public Task<UserQuota?> GetAsync(UserId user, CancellationToken ct) => Task.FromResult(Quotas.GetValueOrDefault(user));

    /// <summary>How many times the previous value was read with the lock (<see cref="GetForUpdateAsync"/>).</summary>
    public int ForUpdateReads { get; private set; }

    public Task<UserQuota?> GetForUpdateAsync(UserId user, CancellationToken ct)
    {
        ForUpdateReads++;
        return GetAsync(user, ct);
    }

    public Task SetAsync(UserQuota quota, CancellationToken ct)
    {
        Quotas[quota.UserId] = quota;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(UserId user, CancellationToken ct)
    {
        Quotas.Remove(user);
        return Task.CompletedTask;
    }
}

internal sealed class FakeIdentityQueries : IIdentityQueries
{
    public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
    public List<IdentityUserSummary> Users { get; } = [];

    /// <summary>Called before each <see cref="GetUserSummaryAsync"/> answers (to simulate a user deactivated in the middle of a reconciliation).</summary>
    public Action<Guid>? OnGetUser { get; set; }

    public IdentityUserSummary Add(string userName, GlobalRole role = GlobalRole.User, IdentityUserStatus status = IdentityUserStatus.Active)
    {
        var user = new IdentityUserSummary(Guid.NewGuid(), userName, userName, role, status, null);
        Users.Add(user);
        return user;
    }

    public void SetStatus(Guid id, IdentityUserStatus status) =>
        Users[Users.FindIndex(u => u.Id == id)] = Users.Single(u => u.Id == id) with { Status = status };

    public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct)
    {
        OnGetUser?.Invoke(userId);
        return Task.FromResult(Users.FirstOrDefault(u => u.Id == userId));
    }

    public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) =>
        Task.FromResult(Users.Any(u => u.Id == userId && u.Status == IdentityUserStatus.Active));

    public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IdentityUserSummary>>(Users.Skip(filter.Skip).Take(filter.Take).ToList());

    public HashSet<Guid> ActiveSessions { get; } = [];
    public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => Task.FromResult(ActiveSessions.Contains(sessionId));
    public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>Allows an action on a Space root if the principal owns it or is superadmin (what the provisional authorization does).</summary>
internal sealed class FakeAuthorization(FakeSpaceRepository spaces) : IAuthorizationService
{
    public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
    {
        var space = spaces.Spaces.Values.FirstOrDefault(s => s.RootNodeId.Value == nodeId);
        if (space is null) return Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Denied(DenialReason.NodeNotFound));
        if (principal.Role == GlobalRole.Superadmin) return Task.FromResult<AuthorizationDecision>(new AuthorizationDecision.Allowed(space.OwnerUserId.Value != principal.UserId)
        {
            Basis = space.OwnerUserId.Value != principal.UserId ? DecisionBasis.Superadmin : DecisionBasis.Owner,
        });
        return Task.FromResult<AuthorizationDecision>(space.OwnerUserId.Value == principal.UserId
            ? new AuthorizationDecision.Allowed(false) { Basis = DecisionBasis.Owner }
            : new AuthorizationDecision.Denied(DenialReason.NotPermitted));
    }
}

internal sealed class CapturingStorageEvents : IStorageEventPublisher
{
    public List<IStorageEvent> Published { get; } = [];

    public Task PublishAsync(IStorageEvent @event, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Published.Add(@event);
        return Task.CompletedTask;
    }
}

internal sealed class FixedStorageSettings(StorageSettingsSnapshot? snapshot = null) : IStorageSettings
{
    public StorageSettingsSnapshot Current { get; } = snapshot ?? new StorageSettingsSnapshot();
}
