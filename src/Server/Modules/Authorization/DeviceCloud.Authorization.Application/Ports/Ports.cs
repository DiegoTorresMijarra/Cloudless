using DeviceCloud.Authorization.Application.Settings;
using DeviceCloud.Authorization.Domain;

namespace DeviceCloud.Authorization.Application.Ports;

// Ids are Guid and the normalized group name a string: the Authorization domain (issue 0074) does not reference Identity or Storage, so it has no
// UserId, NodeId, SpaceId or GroupId types of its own (authorization.md 3.1 names them for readability).

public interface INodeAclRepository
{
    Task<NodeAcl?> GetAsync(Guid node, CancellationToken ct);

    /// <summary>One query with <c>NodeId = ANY(path)</c>: the marks and the ACEs of the user and of the groups on the Nodes of the path.</summary>
    Task<AclSlice> GetSliceAsync(IReadOnlyList<Guid> path, Guid user, IReadOnlyCollection<Guid> groups, CancellationToken ct);

    /// <summary>The slice of <paramref name="path"/> with the ACEs of every principal: the Nodes with a cut or with any ACE, in path order.</summary>
    Task<AclSlice> GetPathAcesAsync(IReadOnlyList<Guid> path, CancellationToken ct);

    /// <summary>Locks the row (<c>FOR UPDATE</c>), creating it empty when missing (<c>INSERT ... ON CONFLICT DO NOTHING</c>). Needs an open transaction.</summary>
    Task<NodeAcl> LockForUpdateAsync(Guid node, Guid space, CancellationToken ct);

    /// <summary>Stores the ACL with <c>Version</c> above the stored one; deletes the row when it is empty and unmarked. A non-empty ACL needs <see cref="NodeAcl.Stamp"/>.</summary>
    Task SaveAsync(NodeAcl acl, CancellationToken ct);

    Task<int> DeleteByNodesAsync(IReadOnlyCollection<Guid> nodes, CancellationToken ct);
    /// <summary>NodeIds of the NodeAcl rows recorded in <paramref name="space"/>, ordered by NodeId, after <paramref name="after"/> (issue 0144).</summary>
    Task<IReadOnlyList<Guid>> ListNodeIdsBySpacePageAsync(Guid space, Guid? after, int take, CancellationToken ct);

    /// <summary>Records <paramref name="space"/> on the rows of <paramref name="nodes"/> that say otherwise, locking them in NodeId order (authorization.md 7.10).
    /// Returns the rows changed; <c>Version</c> is not touched.</summary>
    Task<int> SetSpaceAsync(Guid space, IReadOnlyCollection<Guid> nodes, CancellationToken ct);

    /// <summary>Deletes the rows of <paramref name="nodes"/> that are still recorded in <paramref name="space"/>.</summary>
    Task<int> DeleteByNodesInSpaceAsync(Guid space, IReadOnlyCollection<Guid> nodes, CancellationToken ct);
    IAsyncEnumerable<Guid> ListNodeIdsAsync(CancellationToken ct);

    /// <summary>Up to <paramref name="take"/> NodeIds above <paramref name="after"/> in database order (keyset batches of the reconciliation, issue 0091).</summary>
    Task<IReadOnlyList<Guid>> ListNodeIdsPageAsync(Guid? after, int take, CancellationToken ct);

    Task<Page<SharedEntry>> ListSharedWithAsync(Guid user, IReadOnlyCollection<Guid> groups, PageRequest page, CancellationToken ct);
}

public interface IGroupRepository
{
    Task<UserGroup?> GetAsync(Guid id, CancellationToken ct);
    Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct);
    Task<IReadOnlyList<Guid>> ListGroupIdsOfUserAsync(Guid user, CancellationToken ct);
    Task<Page<GroupSummary>> ListAsync(GroupQuery query, CancellationToken ct);
    Task<IReadOnlyList<Guid>> ListMembersAsync(Guid id, CancellationToken ct);

    /// <summary>Locks the group row (<c>FOR UPDATE</c>). Needs an open transaction.</summary>
    Task<UserGroup?> LockForUpdateAsync(Guid id, CancellationToken ct);

    /// <summary>Locks the group row <c>FOR KEY SHARE</c> (a concurrent delete waits or fails) and tells whether it exists. Needs an open transaction.</summary>
    Task<bool> LockForKeyShareAsync(Guid id, CancellationToken ct);

    /// <summary>A name taken by another group raises <c>group_name_taken</c> (<see cref="AuthorizationDomainException"/>).</summary>
    Task AddAsync(UserGroup group, CancellationToken ct);

    /// <summary>Optimistic concurrency by <see cref="UserGroup.RowVersion"/>: <see cref="AuthorizationConcurrencyException"/> if the row changed or is gone.</summary>
    Task UpdateAsync(UserGroup group, CancellationToken ct);

    /// <summary>Deletes the group, its members and (cascade) its ACEs; returns the ACEs deleted.</summary>
    Task<int> DeleteAsync(Guid id, CancellationToken ct);

    Task<bool> AddMemberAsync(Guid id, Guid user, Guid by, DateTimeOffset at, CancellationToken ct);
    Task<bool> RemoveMemberAsync(Guid id, Guid user, CancellationToken ct);
    Task<int> CountAcesAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Locks (<c>FOR UPDATE</c>, in <c>NodeId</c> order) the ACLs that have an ACE of the group and raises their <c>Version</c>, so an <c>If-Match</c> taken
    /// before the deletion no longer matches (authorization.md 7.4). Needs an open transaction and the group already locked. Returns the number of ACLs.
    /// </summary>
    Task<int> BumpAclVersionsAsync(Guid id, CancellationToken ct);
}

public interface IAdminAssignmentRepository
{
    Task<bool> ExistsAsync(Guid admin, AssignmentTarget target, CancellationToken ct);
    Task<AdminScope> GetScopeAsync(Guid admin, CancellationToken ct);
    Task<IReadOnlyList<Guid>> ListAdminsOfAsync(AssignmentTarget target, CancellationToken ct);

    /// <summary>Every assignment of the admin with its origin and date, ordered by type and target.</summary>
    Task<IReadOnlyList<StoredAssignment>> ListAsync(Guid admin, CancellationToken ct);

    /// <summary>The admins assigned to the target with the origin of each assignment, ordered by admin.</summary>
    Task<IReadOnlyList<TargetAdminRow>> ListByTargetAsync(AssignmentTarget target, CancellationToken ct);

    /// <summary>True if it was created, false if it already existed.</summary>
    Task<bool> AddAsync(AdminAssignment assignment, CancellationToken ct);

    Task<bool> RemoveAsync(Guid admin, AssignmentTarget target, CancellationToken ct);
    Task<int> RemoveAllOfAdminAsync(Guid admin, CancellationToken ct);
    Task<int> RemoveAllForTargetAsync(AssignmentTarget target, CancellationToken ct);

    /// <summary>Up to <paramref name="take"/> assignments strictly after <paramref name="after"/> (keyset, so concurrent removals never shift the pages), ordered by admin, type and target (batches of the reconciliation, issue 0091).</summary>
    Task<IReadOnlyList<AssignmentRow>> ListPageAsync(AssignmentRow? after, int take, CancellationToken ct);
}

/// <summary>Publishes the events of Authorization to the in-process handlers after the use case committed.</summary>
public interface IAuthorizationEventPublisher
{
    Task PublishAsync(DeviceCloud.Authorization.Contracts.IAuthorizationEvent @event, CancellationToken ct);
}

public interface IAuthorizationUnitOfWork
{
    /// <summary>
    /// SERIALIZABLE transaction in the <c>authorization</c> schema. Repeats <paramref name="work"/> whole on <c>40001</c>/<c>40P01</c> with exponential
    /// waits and jitter; when the attempts run out, <see cref="AuthorizationBusyException"/>. Nested calls just run the work.
    /// </summary>
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);

    /// <summary>Read-only snapshot (REPEATABLE READ, READ ONLY) for the evaluator (authorization.md 5.4).</summary>
    Task<T> ReadSnapshotAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct);
}

/// <summary>Where a mutation of an ACL is when it reports to <see cref="IAclMutationHook"/>.</summary>
public enum AclMutationPoint
{
    /// <summary>Transaction just opened, before any lock.</summary>
    InsideTransaction,

    /// <summary>Everything written, locks held, just before the double read of authorization.md 5.4 and the commit.</summary>
    BeforeCommit,
}

/// <summary>
/// Test seam (as <c>IStorageLockHook</c>): lets a test stop an ACL mutation at a known point to force an interleaving without sleeps. The default does
/// nothing and costs nothing.
/// </summary>
public interface IAclMutationHook
{
    Task ReachedAsync(AclMutationPoint point, Guid nodeId, CancellationToken ct);
}

public sealed class NoAclMutationHook : IAclMutationHook
{
    public Task ReachedAsync(AclMutationPoint point, Guid nodeId, CancellationToken ct) => Task.CompletedTask;
}

public interface IAuthorizationSettings
{
    AuthorizationSettingsSnapshot Current { get; }
}
