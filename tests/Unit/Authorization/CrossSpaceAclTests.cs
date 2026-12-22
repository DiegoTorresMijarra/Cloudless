using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Issue 0144: the <c>SpaceId</c> of a NodeAcl row follows its Node between Spaces (authorization.md 7.9). Application layer, with fakes.</summary>
public class CrossSpaceAclTests
{
    private readonly CleanupAcls _acls = new();
    private readonly CleanupStorage _storage = new();
    private readonly CleanupAssignments _assignments = new();
    private readonly CleanupCache _cache = new();
    private readonly CleanupAudit _audit = new();
    private readonly Guid _from = Guid.NewGuid();
    private readonly Guid _to = Guid.NewGuid();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));

    private NodeMovedHandler Moved(int batchSize = 500) => new(_acls, _storage, new CleanupUnitOfWork(), _cache) { BatchSize = batchSize };

    private SpaceDeletedHandler Deleted(int batchSize = 500) =>
        new(_acls, _assignments, new CleanupUnitOfWork(), _cache, _audit, new CleanupEvents(), _time, _storage) { BatchSize = batchSize };

    private ReconcileAcl Reconcile(int batchSize = 500) =>
        new(_acls, _assignments, new CleanupIdentity(), _storage, new CleanupUnitOfWork(), _cache, _audit, new CleanupEvents(), _time) { BatchSize = batchSize };

    private NodeMoved Event(Guid node, Guid from, Guid to) => new(node, Guid.NewGuid(), Guid.NewGuid()) { OldSpaceId = from, NewSpaceId = to };

    /// <summary>A subtree of <paramref name="size"/> Nodes now in <paramref name="space"/>, every one with a row still recorded in <see cref="_from"/>.</summary>
    private List<Guid> MovedSubtree(int size, Guid space)
    {
        var nodes = Enumerable.Range(0, size).Select(_ => Guid.NewGuid()).ToList();
        foreach (var node in nodes)
        {
            _acls.Rows[node] = _from;
            _storage.NodeSpaces[node] = space;
        }
        _storage.Subtrees[nodes[0]] = nodes;
        return nodes;
    }

    [Fact]
    public async Task A_move_between_Spaces_updates_the_whole_subtree_page_by_page_and_a_repeat_changes_nothing()
    {
        var nodes = MovedSubtree(5, _to);
        var outside = Guid.NewGuid();
        _acls.Rows[outside] = _from;

        await Moved(batchSize: 2).HandleAsync(Event(nodes[0], _from, _to), CancellationToken.None);

        Assert.All(nodes, n => Assert.Equal(_to, _acls.Rows[n]));
        Assert.Equal(_from, _acls.Rows[outside]);
        Assert.Equal([2, 2, 1], _storage.SubtreePages);
        Assert.Equal(1, _cache.Clears);

        await Moved(batchSize: 2).HandleAsync(Event(nodes[0], _from, _to), CancellationToken.None);

        Assert.All(nodes, n => Assert.Equal(_to, _acls.Rows[n]));
        Assert.Equal(1, _cache.Clears);
    }

    [Fact]
    public async Task A_late_event_writes_the_Space_the_Node_has_now_not_the_one_in_the_event()
    {
        var third = Guid.NewGuid();
        var nodes = MovedSubtree(2, third);

        await Moved().HandleAsync(Event(nodes[0], _from, _to), CancellationToken.None);

        Assert.All(nodes, n => Assert.Equal(third, _acls.Rows[n]));
    }

    [Fact]
    public async Task A_move_inside_a_Space_reads_and_writes_nothing()
    {
        var nodes = MovedSubtree(2, _to);

        await Moved().HandleAsync(Event(nodes[0], _from, _from), CancellationToken.None);

        Assert.Empty(_storage.SubtreePages);
        Assert.All(nodes, n => Assert.Equal(_from, _acls.Rows[n]));
    }

    // Escenario: error, eliminar el Espacio de origen antes de que llegue el evento
    [Fact]
    public async Task Cleaning_a_deleted_Space_keeps_and_corrects_the_rows_of_Nodes_that_live_in_another_Space()
    {
        var moved = MovedSubtree(3, _to);
        var stillThere = Guid.NewGuid();
        _acls.Rows[stillThere] = _from;
        _storage.NodeSpaces[stillThere] = _from;
        var gone = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var node in gone) _acls.Rows[node] = _from;

        await Deleted(batchSize: 2).HandleAsync(new SpaceDeleted(_from), CancellationToken.None);

        Assert.Equal(moved.Order(), _acls.Rows.Keys);
        Assert.All(moved, n => Assert.Equal(_to, _acls.Rows[n]));
    }

    [Fact]
    public async Task A_failed_location_read_deletes_no_ACL()
    {
        var node = Guid.NewGuid();
        _acls.Rows[node] = _from;
        _storage.LocationFailure = new InvalidOperationException("storage is down");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Deleted().HandleAsync(new SpaceDeleted(_from), CancellationToken.None));

        Assert.Equal([node], _acls.Rows.Keys);
    }

    // Escenario: evento perdido reparado por la reconciliación
    [Fact]
    public async Task Reconciliation_corrects_the_Space_of_a_moved_Node_and_records_it()
    {
        var moved = MovedSubtree(3, _to);
        var orphan = Guid.NewGuid();
        _acls.Rows[orphan] = _from;

        var result = await Reconcile(batchSize: 2).RunAsync(CancellationToken.None);

        Assert.All(moved, n => Assert.Equal(_to, _acls.Rows[n]));
        Assert.Equal(new ReconcileAclResult(1, 0) { AclsMoved = 3 }, result);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(AuthorizationAuditActions.AclReconciled, record.Action);
        Assert.Equal(("1", "3"), (record.Details!["count"], record.Details["spaceCorrected"]));
        Assert.Equal(1, _cache.Clears);
    }

    [Fact]
    public async Task Reconciliation_records_a_correction_even_when_nothing_is_deleted()
    {
        MovedSubtree(1, _to);

        var result = await Reconcile().RunAsync(CancellationToken.None);

        Assert.Equal(1, result.AclsMoved);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(("0", "1"), (record.Details!["count"], record.Details["spaceCorrected"]));
        Assert.Equal(new ReconcileAclResult(0, 0), await Reconcile().RunAsync(CancellationToken.None));
        Assert.Single(_audit.Records);
    }
}
