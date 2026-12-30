using System.Security.Cryptography;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using DomainPrincipalType = DeviceCloud.Storage.Domain.PrincipalType;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

internal sealed class FakeVersions : IFileVersionRepository, INodeVersioningOverrideRepository
{
    public Task LockIdempotencyKeyAsync(string key, CancellationToken ct) => Task.CompletedTask;
    public Task<IdempotentVersion?> FindByIdempotencyKeyAsync(string key, CancellationToken ct) => Task.FromResult<IdempotentVersion?>(null);
    public List<FileVersion> All { get; } = [];
    public Dictionary<NodeId, VersioningPolicy> Overrides { get; } = [];
    public List<string> Log { get; set; } = [];

    public Task<int> CountRetentionCandidatesAsync(NodeId subtreeRoot, VersioningPolicy policy, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>The policy of a File with no override (the one of its Space).</summary>
    public VersioningPolicy SpacePolicy { get; set; } = VersioningPolicy.Default;

    /// <summary>Which Files the hint of <see cref="ListRetentionCandidatesAsync"/> considers active (all by default); the real query reads the state in SQL.</summary>
    public Func<NodeId, bool> FileIsActive { get; set; } = _ => true;

    /// <summary>Runs in <see cref="TryDeleteAsync"/> before the row is looked up: a test uses it to delete the row first, as a concurrent purge would.</summary>
    public Action<FileVersionId>? BeforeTryDelete { get; set; }

    public Task<bool> TryDeleteAsync(FileVersionId id, CancellationToken ct)
    {
        BeforeTryDelete?.Invoke(id);
        var removed = All.RemoveAll(v => v.Id == id) > 0;
        if (removed) Log.Add("version:delete");
        return Task.FromResult(removed);
    }

    /// <summary>The same rule as the SQL: <see cref="RetentionEvaluator"/> over the active Files, ordered by File (and Version).</summary>
    /// <summary>The (1-based) call of <see cref="ListRetentionCandidatesAsync"/> that throws, 0 for none.</summary>
    public int FailListFromCall { get; set; }

    private int _listCalls;

    public Task<IReadOnlyList<RetentionCandidate>> ListRetentionCandidatesAsync(DateTimeOffset now, int batch, NodeId? afterFile, CancellationToken ct)
    {
        if (FailListFromCall > 0 && ++_listCalls >= FailListFromCall)
            throw new InvalidOperationException("database down");
        var candidates = All.GroupBy(v => v.NodeId).Where(g => FileIsActive(g.Key)).OrderBy(g => g.Key.Value)
            .Where(g => afterFile is not { } after || g.Key.Value.CompareTo(after.Value) > 0)
            .SelectMany(g => RetentionEvaluator.Purgeable(g.ToList(), FindNearestAsync(g.Key, ct).Result ?? SpacePolicy, now)
                .OrderBy(v => v.Id.Value).Select(v => new RetentionCandidate(g.Key, v.Id)))
            .Take(batch).ToList();
        return Task.FromResult<IReadOnlyList<RetentionCandidate>>(candidates);
    }
    public Task<FileVersion?> GetAsync(FileVersionId id, CancellationToken ct) => Task.FromResult(All.FirstOrDefault(v => v.Id == id));
    public Task<FileVersion?> GetCurrentAsync(NodeId file, CancellationToken ct) => Task.FromResult(All.FirstOrDefault(v => v.NodeId == file && v.IsCurrent));
    public Task<IReadOnlyDictionary<NodeId, FileVersion>> GetCurrentManyAsync(IReadOnlyCollection<NodeId> nodes, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<NodeId, FileVersion>>(All.Where(v => v.IsCurrent && nodes.Contains(v.NodeId)).ToDictionary(v => v.NodeId));

    public Task<IReadOnlyList<FileVersion>> ListAsync(NodeId file, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FileVersion>>(All.Where(v => v.NodeId == file).OrderByDescending(v => v.SourceMTime).ToList());

    public Task AddAsync(FileVersion version, CancellationToken ct)
    {
        if (version.IsCurrent && All.Any(v => v.NodeId == version.NodeId && v.IsCurrent))
            throw new StorageUniqueViolationException("ux_file_versions_current");
        Log.Add($"version:add:{version.BlobHash}");
        All.Add(version);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(FileVersion version, CancellationToken ct)
    {
        Log.Add($"version:update:{version.BlobHash}");
        All[All.FindIndex(v => v.Id == version.Id)] = version;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(FileVersionId id, CancellationToken ct)
    {
        Log.Add("version:delete");
        All.RemoveAll(v => v.Id == id);
        return Task.CompletedTask;
    }

    Task<NodeVersioningOverride?> INodeVersioningOverrideRepository.GetAsync(NodeId node, CancellationToken ct) => throw new NotSupportedException();
    public Func<NodeId, IEnumerable<NodeId>> SelfAndAncestors { get; set; } = node => [node];

    public Task<VersioningPolicy?> FindNearestAsync(NodeId node, CancellationToken ct) =>
        Task.FromResult(SelfAndAncestors(node).Where(Overrides.ContainsKey).Select(n => (VersioningPolicy?)Overrides[n]).FirstOrDefault());
    public Task<NodeVersioningOverride?> FindNearestOverrideAsync(NodeId node, CancellationToken ct) => throw new NotSupportedException();
    public Task SetAsync(NodeVersioningOverride value, CancellationToken ct) => throw new NotSupportedException();
    public Task RemoveAsync(NodeId node, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeBlobIndex : IBlobIndex
{
    public Dictionary<BlobHash, BlobRecord> Rows { get; } = [];
    public List<string> Log { get; set; } = [];
    public bool VanishOnConfirm { get; set; }
    public Action? BeforeConfirm { get; set; }

    public Task<BlobRecord?> GetAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Rows.GetValueOrDefault(hash));

    public Task<BlobReservation> ReserveAsync(BlobHash hash, long size, DateTimeOffset at, CancellationToken ct)
    {
        Log.Add("blob:reserve");
        if (!Rows.TryGetValue(hash, out var row))
        {
            Rows[hash] = new BlobRecord(hash, size, at, null, 0, BlobState.Pending, null, null);
            return Task.FromResult(BlobReservation.Reserved);
        }
        return Task.FromResult(row.State switch
        {
            BlobState.Present => BlobReservation.AlreadyPresent,
            BlobState.Deleting => BlobReservation.Unavailable,
            _ => BlobReservation.Reserved,
        });
    }

    public Task<BlobConfirmation> ConfirmAsync(BlobHash hash, DateTimeOffset at, CancellationToken ct, long? verifiedSize = null)
    {
        Log.Add("blob:confirm");
        BeforeConfirm?.Invoke();
        if (VanishOnConfirm) Rows.Remove(hash);
        if (!Rows.TryGetValue(hash, out var row) || row.State == BlobState.Deleting)
            return Task.FromResult(BlobConfirmation.Unavailable);
        Rows[hash] = row with { State = BlobState.Present, StoredAt = at };
        return Task.FromResult(BlobConfirmation.Confirmed);
    }

    public Task<BlobRecord?> LockAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<BlobRecord>> LockManyAsync(IReadOnlyCollection<BlobHash> hashes, CancellationToken ct)
    {
        var ordered = hashes.Distinct().OrderBy(h => h.Value, StringComparer.Ordinal).ToList();
        Log.Add("blob:lock:" + string.Join(",", ordered.Select(h => h.Value[..1])));
        return Task.FromResult<IReadOnlyList<BlobRecord>>(ordered.Select(h => Rows.GetValueOrDefault(h)).OfType<BlobRecord>().ToList());
    }

    public Task AddReferenceAsync(BlobHash hash, CancellationToken ct)
    {
        Log.Add("blob:ref+");
        Rows[hash] = Rows[hash] with { RefCount = Rows[hash].RefCount + 1 };
        return Task.CompletedTask;
    }

    public Task RemoveReferenceAsync(BlobHash hash, CancellationToken ct)
    {
        Log.Add("blob:ref-");
        Rows[hash] = Rows[hash] with { RefCount = Math.Max(0, Rows[hash].RefCount - 1) };
        return Task.CompletedTask;
    }

    // The garbage-collection operations are exercised with GcFakeBlobIndex (CollectGarbageTests).
    public Task<long> CountReferencesAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();
    public Task<MarkBatch> MarkAsync(BlobHash? after, int batchSize, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null) => throw new NotSupportedException();
    public IAsyncEnumerable<BlobHash> ListSweepCandidatesAsync(DateTimeOffset orphanedBefore, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> TryBeginDeleteAsync(BlobHash hash, DateTimeOffset orphanedBefore, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null) => throw new NotSupportedException();
    public Task CompleteDeleteAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<BlobHash> ListStalledDeletionsAsync(DateTimeOffset deletingBefore, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<BlobHash> ListAbandonedReservationsAsync(DateTimeOffset reservedBefore, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> TryBeginDeleteAbandonedAsync(BlobHash hash, DateTimeOffset reservedBefore, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
    public Task<int> RecordStraysAsync(IReadOnlyCollection<BlobHash> hashes, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<BlobHash> ListStrayCandidatesAsync(DateTimeOffset seenBefore, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> TryClaimStrayAsync(BlobHash hash, DateTimeOffset seenBefore, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeBlobStore : IBlobStore
{
    public Dictionary<BlobHash, byte[]> Objects { get; } = [];
    public List<string> Log { get; set; } = [];
    public int Puts { get; private set; }

    public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Objects.ContainsKey(hash));

    public async Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct)
    {
        Log.Add("store:put");
        Puts++;
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct); // the verifying stream throws on the last read: nothing is stored
        Objects[hash] = buffer.ToArray();
    }

    public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(Objects[hash]));
    public Task DeleteAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class DecidingAuthorization(Func<string, Guid, AuthorizationDecision> decide) : IAuthorizationService
{
    public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
        Task.FromResult(decide(action, nodeId));
}

internal sealed class BusyUnitOfWork : IStorageUnitOfWork
{
    public int Calls { get; private set; }

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        Calls++;
        throw new StorageBusyException("retries exhausted");
    }

    public Task<T> WithSavepointAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
}

/// <summary>Issue 0055 (storage.md 6.5), application layer (ADR-0017): <c>StoreBlob</c> and <c>CommitVersion</c> with fakes of every port.</summary>
public class CommitVersionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T10 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T09 = T10.AddHours(-1);

    private readonly List<string> _log = [];
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly FakeBlobStore _store = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeUserQuotas _userQuotas = new();
    internal FakeQuotaReservations Reservations { get; } = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Space _space;
    private readonly Node _root;
    private readonly Node _docs;
    private readonly Guid _lucia = Guid.NewGuid();
    private readonly Guid _pablo = Guid.NewGuid();
    private Func<string, Guid, AuthorizationDecision> _decide = (_, _) => new AuthorizationDecision.Allowed(false);

    public CommitVersionTests()
    {
        _uow.Counters = _counters;
        _nodes.Log = _log;
        _versions.Log = _log;
        _versions.SelfAndAncestors = node =>
        {
            var chain = new List<NodeId>();
            for (NodeId? n = node; n is { } id && _nodes.Nodes.ContainsKey(id); n = _nodes.Nodes[id].ParentId)
                chain.Add(id);
            return chain;
        };
        _blobs.Log = _log;
        _store.Log = _log;
        _counters.Log = _log;
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(_lucia), null, null, 30, Now);
        _space = space;
        _root = root;
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _docs = Add(root, "Docs", NodeKind.Folder);
    }

    private Node Add(Node parent, string name, NodeKind kind)
    {
        var ancestors = new List<Node>();
        for (var p = parent.ParentId; p is { } id; p = _nodes.Nodes[id].ParentId)
            ancestors.Add(_nodes.Nodes[id]);
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 20, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private StorageIngestion Sut(IStorageUnitOfWork? uow = null)
    {
        var guard = new NodeAccessGuard(new DecidingAuthorization(_decide), _audit, _time);
        var settings = new FixedStorageSettings();
        var useCases = new NodeUseCases(_nodes, _spaces, _versions, _versions, uow ?? _uow, settings, guard, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        var trash = new NodeTrash(_nodes, _spaces, uow ?? _uow, settings, guard, new DecidingAuthorization(_decide), FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        return new StorageIngestion(_nodes, useCases, trash, guard, _spaces, _versions, _versions, _blobs, _store, _counters, _userQuotas, Reservations, uow ?? _uow, settings, _audit, _events, new FakeIngestionReads(_nodes, _versions), _time);
    }

    private CurrentPrincipal Principal(Guid? user = null) =>
        new(PrincipalType.Device, Guid.NewGuid(), user ?? _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static BlobHash H(char c) => new(new string(c, 64));

    private void Present(BlobHash hash, long size, BlobState state = BlobState.Present) =>
        _blobs.Rows[hash] = new BlobRecord(hash, size, Now, Now, 0, state, null, null);

    private static CommitVersionRequest Request(Node parent, string name, BlobHash hash, long size, DateTimeOffset mtime, Guid? device = null) =>
        new(parent.Id.Value, name, hash.Value, size, mtime, device);

    private Node? FileNamed(string name) => _nodes.Nodes.Values.FirstOrDefault(n => n.Kind == NodeKind.File && n.Name.Value == name);

    // Escenario: primera Versión
    [Fact]
    public async Task The_first_version_creates_the_file_references_the_blob_charges_usage_audits_and_publishes()
    {
        Present(H('a'), 100);
        var device = Guid.NewGuid();

        var result = await Sut().CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 100, T10, device), default);

        var created = Assert.IsType<CommitVersionResult.Created>(result);
        Assert.True(created.IsCurrent);
        var file = Assert.IsType<Node>(FileNamed("a.jpg"));
        Assert.Equal(file.Id.Value, created.NodeId);
        var version = Assert.Single(_versions.All);
        Assert.True(version.IsCurrent);
        Assert.Equal(device, version.DeviceId?.Value);
        Assert.Equal(1, _blobs.Rows[H('a')].RefCount);
        Assert.Equal(100, _counters.Used[UsageScope.ForSpace(_space.Id)]);
        Assert.Equal(100, _counters.Used[UsageScope.ForUser(new UserId(_lucia))]);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.VersionCreated, record.Action);
        Assert.Equal(file.Id.Value, record.NodeId);
        Assert.Equal(created.VersionId, record.TargetId);
        Assert.Contains(_events.Published, e => e is NodeCreated { Kind: "file" } n && n.NodeId == file.Id.Value && n.ParentId == _docs.Id.Value);
        var published = Assert.Single(_events.Published.OfType<FileVersionCreated>());
        Assert.Equal((created.VersionId, file.Id.Value, _space.Id.Value, H('a').Value, 100L, true), (published.VersionId, published.NodeId, published.SpaceId, published.BlobHash, published.Size, published.IsCurrent));
        Assert.Equal(_lucia, published.UploadedByUserId);
    }

    // Orden global de bloqueos (storage.md 6.4): Nodos, después Blobs, después contadores, y solo entonces las escrituras.
    [Fact]
    public async Task Locks_nodes_then_blobs_then_counters_before_writing_the_version()
    {
        Present(H('a'), 100);

        await Sut().CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 100, T10), default);

        var order = _log.Select(e => e.Split(':')[0] + ":" + e.Split(':')[1]).ToList();
        var firstNode = order.FindIndex(e => e.StartsWith("node:"));
        var blobLock = order.IndexOf("blob:lock");
        var firstCounter = order.FindIndex(e => e.StartsWith("counter:"));
        var versionAdd = order.IndexOf("version:add");
        Assert.True(firstNode >= 0 && firstNode < blobLock, string.Join(" ", _log));
        Assert.True(blobLock < firstCounter && firstCounter < versionAdd, string.Join(" ", _log));
        Assert.Equal(NodeLockMode.Share, Enum.Parse<NodeLockMode>(_log[firstNode].Split(':')[1]));
    }

    [Fact]
    public async Task Locks_the_existing_file_for_update_and_the_parent_shared_in_id_order()
    {
        Present(H('a'), 100);
        Present(H('b'), 50);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 100, T09), default);
        _log.Clear();

        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('b'), 50, T10), default);

        var file = FileNamed("doc.txt")!;
        var locks = _log.Where(e => e.StartsWith("node:")).ToList();
        var expected = new[] { $"node:Share:{_docs.Id.Value:D}", $"node:Update:{file.Id.Value:D}" }
            .OrderBy(e => e.Split(':', 3)[2], StringComparer.Ordinal).ToList();
        Assert.Equal(expected, locks);
    }

    // Escenario: deduplicación
    [Fact]
    public async Task A_blob_that_is_already_present_is_referenced_twice_and_usage_adds_both_versions()
    {
        Present(H('a'), 100);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 100, T10), default);

        var result = await sut.CommitVersionAsync(Principal(), Request(_docs, "b.jpg", H('a'), 100, T10), default);

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal(2, _blobs.Rows[H('a')].RefCount);
        Assert.Equal(200, _counters.Used[UsageScope.ForSpace(_space.Id)]);
        Assert.Equal(0, _store.Puts);
    }

    // Escenario: dos Dispositivos con versiones distintas
    [Fact]
    public async Task An_older_version_from_another_device_is_kept_and_the_current_one_does_not_change()
    {
        Present(H('a'), 10);
        Present(H('b'), 20);
        var sut = Sut();
        var pc = Guid.NewGuid();
        var first = (CommitVersionResult.Created)await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 10, T10, pc), default);

        var result = await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('b'), 20, T09, Guid.NewGuid()), default);

        var second = Assert.IsType<CommitVersionResult.Created>(result);
        Assert.False(second.IsCurrent);
        Assert.Equal(2, _versions.All.Count);
        Assert.Equal(first.VersionId, Assert.Single(_versions.All, v => v.IsCurrent).Id.Value);
        Assert.Equal(30, _counters.Used[UsageScope.ForSpace(_space.Id)]);
        Assert.Contains(_events.Published.OfType<FileVersionCreated>(), e => e.VersionId == second.VersionId && !e.IsCurrent);
    }

    [Fact]
    public async Task A_newer_version_demotes_the_previous_current_one_before_the_new_one_is_inserted()
    {
        Present(H('a'), 10);
        Present(H('b'), 20);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 10, T09), default);
        _log.Clear();

        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('b'), 20, T10), default);

        Assert.True(_log.IndexOf($"version:update:{H('a')}") < _log.IndexOf($"version:add:{H('b')}"), string.Join(" ", _log));
        var current = Assert.Single(_versions.All, v => v.IsCurrent);
        Assert.Equal(H('b'), current.BlobHash);
        Assert.NotNull(Assert.Single(_versions.All, v => !v.IsCurrent).SupersededAt);
    }

    // Escenario: sin cambios
    [Fact]
    public async Task The_same_blob_as_the_current_version_is_unchanged_and_writes_nothing()
    {
        Present(H('a'), 10);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 10, T10), default);
        var audit = _audit.Records.Count;
        var published = _events.Published.Count;

        var result = await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 10, T10.AddMinutes(5)), default);

        Assert.IsType<CommitVersionResult.Unchanged>(result);
        Assert.Single(_versions.All);
        Assert.Equal(1, _blobs.Rows[H('a')].RefCount);
        Assert.Equal(10, _counters.Used[UsageScope.ForSpace(_space.Id)]);
        Assert.Equal(audit, _audit.Records.Count);
        Assert.Equal(published, _events.Published.Count);
    }

    // Escenario: reintento tras perder la respuesta
    [Fact]
    public async Task A_retry_of_a_non_current_version_is_unchanged_and_usage_does_not_change()
    {
        Present(H('a'), 10);
        Present(H('b'), 20);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('b'), 20, T10), default);
        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 10, T09), default);
        var used = _counters.Used[UsageScope.ForSpace(_space.Id)];

        var result = await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 10, T09), default);

        Assert.IsType<CommitVersionResult.Unchanged>(result);
        Assert.Equal(2, _versions.All.Count);
        Assert.Equal(used, _counters.Used[UsageScope.ForSpace(_space.Id)]);
    }

    // Escenario: versionado desactivado
    [Fact]
    public async Task With_versioning_off_a_newer_version_replaces_the_old_one_releases_its_size_and_publishes_purged()
    {
        _versions.Overrides[_docs.Id] = VersioningPolicy.Create(false, null, null);
        Present(H('a'), 100);
        Present(H('b'), 30);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 100, T09), default);
        var old = Assert.Single(_versions.All);
        _log.Clear();

        var result = await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('b'), 30, T10), default);

        Assert.IsType<CommitVersionResult.Created>(result);
        var only = Assert.Single(_versions.All);
        Assert.Equal(H('b'), only.BlobHash);
        Assert.Equal(0, _blobs.Rows[H('a')].RefCount);
        Assert.Equal(1, _blobs.Rows[H('b')].RefCount);
        Assert.Equal(30, _counters.Used[UsageScope.ForSpace(_space.Id)]);
        Assert.Equal(30, _counters.Used[UsageScope.ForUser(new UserId(_lucia))]);
        Assert.True(_log.IndexOf("version:delete") < _log.IndexOf($"version:add:{H('b')}"), string.Join(" ", _log));
        Assert.Equal("blob:lock:a,b", _log.Single(e => e.StartsWith("blob:lock")));
        var purged = Assert.Single(_events.Published.OfType<FileVersionPurged>());
        Assert.Equal(FilePurgeReason.Replaced, purged.Reason);
        Assert.Equal(old.Id.Value, purged.VersionId);
        Assert.Equal(H('a').Value, purged.BlobHash);
        Assert.Equal("doc.txt", purged.Name);
        Assert.True(purged.WasCurrent);
        Assert.Equal(_space.Id.Value, purged.SpaceId);
        Assert.Equal([_docs.Id.Value, _root.Id.Value], purged.AncestorIds);
    }

    [Fact]
    public async Task With_versioning_off_an_older_version_is_superseded_and_nothing_is_stored()
    {
        _versions.Overrides[_docs.Id] = VersioningPolicy.Create(false, null, null);
        Present(H('a'), 100);
        Present(H('b'), 30);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 100, T10), default);

        var result = await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('b'), 30, T09), default);

        Assert.IsType<CommitVersionResult.Superseded>(result);
        Assert.Single(_versions.All);
        Assert.Equal(0, _blobs.Rows[H('b')].RefCount);
        Assert.Equal(100, _counters.Used[UsageScope.ForSpace(_space.Id)]);
    }

    // Delta neto con dos autores (storage.md 2.6)
    [Fact]
    public async Task With_versioning_off_and_two_authors_the_space_gets_the_net_delta_and_each_user_their_own_change()
    {
        _versions.Overrides[_docs.Id] = VersioningPolicy.Create(false, null, null);
        Present(H('a'), 100);
        Present(H('b'), 30);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(_lucia), Request(_docs, "doc.txt", H('a'), 100, T09), default);

        await sut.CommitVersionAsync(Principal(_pablo), Request(_docs, "doc.txt", H('b'), 30, T10), default);

        Assert.Equal(30, _counters.Used[UsageScope.ForSpace(_space.Id)]);
        Assert.Equal(0, _counters.Used[UsageScope.ForUser(new UserId(_lucia))]);
        Assert.Equal(30, _counters.Used[UsageScope.ForUser(new UserId(_pablo))]);
    }

    // Escenario: Blob que el GC está borrando
    [Theory]
    [InlineData(BlobState.Deleting)]
    [InlineData(BlobState.Pending)]
    public async Task A_blob_that_is_not_present_is_unavailable_and_nothing_is_published(BlobState state)
    {
        Present(H('a'), 100, state);

        var result = await Sut().CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 100, T10), default);

        Assert.IsType<CommitVersionResult.BlobUnavailable>(result);
        Assert.Empty(_versions.All);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published.OfType<FileVersionCreated>());
        Assert.Equal(0, _blobs.Rows[H('a')].RefCount);
    }

    [Fact]
    public async Task A_blob_without_a_row_is_unavailable()
    {
        var result = await Sut().CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('f'), 100, T10), default);

        Assert.IsType<CommitVersionResult.BlobUnavailable>(result);
    }

    // Escenario: nombre ocupado por una carpeta
    [Fact]
    public async Task A_folder_with_the_name_gives_name_conflict()
    {
        Present(H('a'), 100);
        Add(_docs, "a.jpg", NodeKind.Folder);

        var result = await Sut().CommitVersionAsync(Principal(), Request(_docs, "A.JPG", H('a'), 100, T10), default);

        Assert.IsType<CommitVersionResult.NameConflict>(result);
        Assert.Empty(_versions.All);
    }

    // Escenario: dos commits crean a la vez el mismo File nuevo
    [Fact]
    public async Task Losing_the_race_to_create_the_file_uses_the_winner_file_and_never_answers_name_conflict()
    {
        Present(H('a'), 10);
        Present(H('b'), 20);
        Node? winner = null;
        _nodes.BeforeAdd = node =>
        {
            if (winner is not null || node.Kind != NodeKind.File) return;
            _nodes.BeforeAdd = null;
            winner = Add(_docs, "nota.txt", NodeKind.File); // the other commit got there first (its insert is visible now)
            _versions.All.Add(new FileVersion(FileVersionId.New(), winner.Id, H('a'), 10, T10, Now, PrincipalRef.ForUser(new UserId(_pablo)), null, true));
            _blobs.Rows[H('a')] = _blobs.Rows[H('a')] with { RefCount = 1 };
        };
        var uow = new FakeUnitOfWork();

        var result = await Sut(uow).CommitVersionAsync(Principal(), Request(_docs, "nota.txt", H('b'), 20, T09), default);

        var created = Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Equal(winner!.Id.Value, created.NodeId);
        Assert.Equal(1, uow.SavepointRollbacks);
        Assert.Single(_nodes.Nodes.Values, n => n.Kind == NodeKind.File);
        Assert.Equal(2, _versions.All.Count);
        Assert.Single(_versions.All, v => v.IsCurrent);
    }

    // Escenario: alta bajo una carpeta que se envía a la papelera
    [Fact]
    public async Task A_parent_in_the_trash_gives_node_in_trash_and_creates_nothing()
    {
        Present(H('a'), 10);
        _docs.Trash(PrincipalRef.ForUser(new UserId(_lucia)), _docs.Id, Now);

        var result = await Sut().CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 10, T10), default);

        Assert.IsType<CommitVersionResult.NodeInTrash>(result);
        Assert.Null(FileNamed("a.jpg"));
        Assert.Empty(_versions.All);
    }

    [Fact]
    public async Task A_file_trashed_under_the_lock_is_revalidated_and_the_lookup_repeats_at_most_three_times_then_busy()
    {
        Present(H('a'), 10);
        var stale = Add(_docs, "doc.txt", NodeKind.File);
        // Every lock finds the File changed: the lookup runs again, three times in all, then the commit is Busy (storage.md 6.5, 3.1).
        _nodes.AfterLock = locked => locked.Select(n => n.Id == stale.Id
            ? Node.Rehydrate(n.Id, n.SpaceId, n.ParentId, n.Kind, n.Name, n.DeviceId, NodeState.Trashed, Now, null, n.Id, null, n.CreatedAt, n.UpdatedAt)
            : n).ToList();
        var uow = new FakeUnitOfWork();

        var result = await Sut(uow).CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 10, T10), default);

        Assert.IsType<CommitVersionResult.Busy>(result);
        Assert.Equal(3, _nodes.Lookups);
        Assert.Equal(3, uow.SavepointRollbacks);
        Assert.Empty(_versions.All);
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task Without_write_on_the_parent_the_result_is_denied_and_access_denied_is_audited()
    {
        Present(H('a'), 10);
        _decide = (_, _) => new AuthorizationDecision.Denied(DenialReason.NotPermitted);

        var result = await Sut().CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 10, T10), default);

        Assert.IsType<CommitVersionResult.Denied>(result);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, record.Action);
        Assert.Empty(_log);
    }

    // Issue 0077: the path of the Node kept changing while it was authorized.
    [Fact]
    public async Task When_authorization_runs_out_of_rechecks_the_result_is_busy_and_nothing_is_created()
    {
        Present(H('a'), 10);
        _decide = (_, _) => throw new DeviceCloud.Authorization.Contracts.AuthorizationBusyException("path kept changing");

        var result = await Sut().CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 10, T10), default);

        Assert.IsType<CommitVersionResult.Busy>(result);
        Assert.Empty(_versions.All);
    }

    [Fact]
    public async Task Asks_for_write_on_the_parent()
    {
        Present(H('a'), 10);
        var asked = new List<(string Action, Guid Node)>();
        _decide = (action, node) =>
        {
            asked.Add((action, node));
            return new AuthorizationDecision.Allowed(false);
        };

        await Sut().CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 10, T10), default);

        Assert.Equal((NodeActions.Write, _docs.Id.Value), Assert.Single(asked));
    }

    // Reintentos agotados
    [Fact]
    public async Task When_the_unit_of_work_runs_out_of_retries_the_result_is_busy()
    {
        Present(H('a'), 10);
        var uow = new BusyUnitOfWork();

        var result = await Sut(uow).CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 10, T10), default);

        Assert.IsType<CommitVersionResult.Busy>(result);
        Assert.Equal(1, uow.Calls);
    }

    [Fact]
    public async Task An_invalid_request_is_reported_with_its_code()
    {
        Present(H('a'), 10);
        var file = Add(_docs, "doc.txt", NodeKind.File);
        var sut = Sut();

        Assert.Equal(StorageErrorCodes.InvalidName, Assert.IsType<CommitVersionResult.Invalid>(await sut.CommitVersionAsync(Principal(), Request(_docs, "a/b", H('a'), 10, T10), default)).Code);
        Assert.Equal("invalid_hash", Assert.IsType<CommitVersionResult.Invalid>(await sut.CommitVersionAsync(Principal(), new CommitVersionRequest(_docs.Id.Value, "a.jpg", "XYZ", 10, T10, null), default)).Code);
        Assert.Equal(StorageErrorCodes.ParentNotFolder, Assert.IsType<CommitVersionResult.Invalid>(await sut.CommitVersionAsync(Principal(), Request(file, "a.jpg", H('a'), 10, T10), default)).Code);
        Assert.Equal(NodeErrorCodes.NodeNotFound, Assert.IsType<CommitVersionResult.Invalid>(await sut.CommitVersionAsync(Principal(), new CommitVersionRequest(Guid.NewGuid(), "a.jpg", H('a').Value, 10, T10, null), default)).Code);
        Assert.Equal("invalid_size", Assert.IsType<CommitVersionResult.Invalid>(await sut.CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), -1, T10), default)).Code);
    }

    // Consultas de la fachada
    [Fact]
    public async Task Reports_whether_a_blob_is_available_and_the_current_hash_of_a_file()
    {
        Present(H('a'), 10);
        Present(H('d'), 10, BlobState.Deleting);
        var sut = Sut();
        await sut.CommitVersionAsync(Principal(), Request(_docs, "doc.txt", H('a'), 10, T10), default);

        Assert.True(await sut.IsBlobAvailableAsync(H('a').Value, default));
        Assert.False(await sut.IsBlobAvailableAsync(H('d').Value, default));
        Assert.False(await sut.IsBlobAvailableAsync(H('f').Value, default));
        Assert.Equal(H('a').Value, await sut.GetCurrentHashAsync(_docs.Id.Value, "DOC.txt", default));
        Assert.Null(await sut.GetCurrentHashAsync(_docs.Id.Value, "other.txt", default));
    }

    // ---- StoreBlobAsync (storage.md 6.5, pasos 2.1 a 2.3) ----------------------------------------------------------------------

    private static (BlobHash Hash, byte[] Content) Content(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return (BlobHash.FromBytes(SHA256.HashData(bytes)), bytes);
    }

    [Fact]
    public async Task StoreBlob_reserves_before_the_put_and_confirms_after()
    {
        var (hash, bytes) = Content("hello");

        var result = await Sut().StoreBlobAsync(hash.Value, new MemoryStream(bytes), bytes.Length, default);

        Assert.Equal(BlobStoreResult.Stored, result);
        Assert.Equal(["blob:reserve", "store:put", "blob:confirm"], _log);
        Assert.Equal(BlobState.Present, _blobs.Rows[hash].State);
        Assert.Equal(bytes, _store.Objects[hash]);
    }

    [Fact]
    public async Task StoreBlob_of_a_present_blob_uploads_nothing()
    {
        var (hash, bytes) = Content("hello");
        Present(hash, bytes.Length);

        var result = await Sut().StoreBlobAsync(hash.Value, new MemoryStream(bytes), bytes.Length, default);

        Assert.Equal(BlobStoreResult.AlreadyPresent, result);
        Assert.Equal(0, _store.Puts);
    }

    [Fact]
    public async Task StoreBlob_of_a_blob_being_deleted_is_unavailable_without_uploading()
    {
        var (hash, bytes) = Content("hello");
        Present(hash, bytes.Length, BlobState.Deleting);

        var result = await Sut().StoreBlobAsync(hash.Value, new MemoryStream(bytes), bytes.Length, default);

        Assert.Equal(BlobStoreResult.Unavailable, result);
        Assert.Equal(0, _store.Puts);
    }

    // Escenario: el GC empieza a borrar el Blob durante la subida
    [Fact]
    public async Task StoreBlob_is_unavailable_when_the_row_is_deleting_or_gone_at_the_confirmation()
    {
        var (hash, bytes) = Content("hello");
        _blobs.BeforeConfirm = () => _blobs.Rows[hash] = _blobs.Rows[hash] with { State = BlobState.Deleting };

        var deleting = await Sut().StoreBlobAsync(hash.Value, new MemoryStream(bytes), bytes.Length, default);

        Assert.Equal(BlobStoreResult.Unavailable, deleting);
        Assert.DoesNotContain(_blobs.Rows.Values, r => r.State == BlobState.Present);

        _blobs.Rows.Clear();
        _blobs.BeforeConfirm = null;
        _blobs.VanishOnConfirm = true;
        var gone = await Sut().StoreBlobAsync(hash.Value, new MemoryStream(bytes), bytes.Length, default);

        Assert.Equal(BlobStoreResult.Unavailable, gone);
        Assert.Empty(_blobs.Rows);
    }

    // Escenario: hash que no coincide
    [Fact]
    public async Task StoreBlob_with_content_that_does_not_match_the_hash_fails_and_the_blob_never_becomes_present()
    {
        var (declared, _) = Content("hello");
        var other = System.Text.Encoding.UTF8.GetBytes("hellO");

        var result = await Sut().StoreBlobAsync(declared.Value, new MemoryStream(other), other.Length, default);

        Assert.Equal(BlobStoreResult.HashMismatch, result);
        Assert.DoesNotContain(_blobs.Rows.Values, r => r.State == BlobState.Present);
        Assert.Empty(_store.Objects);
        Assert.DoesNotContain("blob:confirm", _log);
    }

    [Fact]
    public async Task StoreBlob_is_busy_when_the_unit_of_work_runs_out_of_retries()
    {
        var (hash, bytes) = Content("hello");

        var result = await Sut(new BusyUnitOfWork()).StoreBlobAsync(hash.Value, new MemoryStream(bytes), bytes.Length, default);

        Assert.Equal(BlobStoreResult.Busy, result);
        Assert.Equal(0, _store.Puts);
    }

    // ---- 0056: cuotas por Espacio y por usuario --------------------------------------------------------------------------------

    private const long MB = 1_000_000;

    private UsageScope SpaceScope => UsageScope.ForSpace(_space.Id);
    private static UsageScope UserScope(Guid user) => UsageScope.ForUser(new UserId(user));

    private async Task<CommitVersionResult> CommitSizedAsync(StorageIngestion sut, string name, char hash, long size, Guid? user = null, DateTimeOffset? mtime = null, CancellationToken ct = default)
    {
        Present(H(hash), size);
        return await sut.CommitVersionAsync(Principal(user), Request(_docs, name, H(hash), size, mtime ?? T10), ct);
    }

    // Escenario: Versión rechazada por la cuota del Espacio
    [Fact]
    public async Task A_version_that_does_not_fit_in_the_space_quota_is_QuotaExceeded_space_and_nothing_is_created()
    {
        _space.SetQuota(1000 * MB, Now);
        _counters.Used[SpaceScope] = 950 * MB;
        var sut = Sut();

        var result = await CommitSizedAsync(sut, "big.bin", 'a', 100 * MB);

        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
        Assert.Empty(_versions.All);
        Assert.Equal(0, _blobs.Rows[H('a')].RefCount);
        Assert.Equal(950 * MB, _counters.Used[SpaceScope]);
        Assert.Equal(1, _uow.SavepointRollbacks);
        Assert.DoesNotContain(_events.Published, e => e is FileVersionCreated or NodeCreated);
        var exceeded = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.QuotaExceeded);
        Assert.Equal(_space.Id.Value, exceeded.TargetId);
        Assert.Equal("space", exceeded.Details["scope"]);
        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.VersionCreated);
    }

    // Escenario: Versión rechazada por la cuota del usuario
    [Fact]
    public async Task A_version_that_does_not_fit_in_the_user_quota_is_QuotaExceeded_user_even_in_a_space_without_quota()
    {
        _userQuotas.Quotas[new UserId(_pablo)] = new UserQuota(new UserId(_pablo), 500 * MB);
        _counters.Used[UserScope(_pablo)] = 480 * MB;

        var result = await CommitSizedAsync(Sut(), "x.bin", 'a', 30 * MB, _pablo);

        Assert.Equal("user", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
        Assert.Empty(_versions.All);
        Assert.Equal(480 * MB, _counters.Used[UserScope(_pablo)]);
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.QuotaExceeded && r.Details["scope"] == "user" && r.TargetId == _pablo);
    }

    // Orden de contadores: el Espacio se comprueba antes que el usuario.
    [Fact]
    public async Task The_space_counter_is_checked_before_the_user_counter_and_both_quotas_are_enforced()
    {
        _space.SetQuota(100 * MB, Now);
        _userQuotas.Quotas[new UserId(_pablo)] = new UserQuota(new UserId(_pablo), 10 * MB);
        _counters.Used[SpaceScope] = 95 * MB;
        _counters.Used[UserScope(_pablo)] = 8 * MB;

        // 8 MB: no cabe en el Espacio (103 > 100) ni en el usuario (16 > 10): responde el Espacio, el primero del orden.
        var both = await CommitSizedAsync(Sut(), "x.bin", 'a', 8 * MB, _pablo);
        // 4 MB: cabe en el Espacio, no en el usuario.
        var onlyUser = await CommitSizedAsync(Sut(), "y.bin", 'b', 4 * MB, _pablo);

        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(both).Scope);
        Assert.Equal("user", Assert.IsType<CommitVersionResult.QuotaExceeded>(onlyUser).Scope);
    }

    // Escenario: aviso al 80 %
    [Fact]
    public async Task Crossing_80_percent_publishes_the_threshold_once()
    {
        _space.SetQuota(100 * MB, Now);
        _counters.Used[SpaceScope] = 70 * MB;
        var sut = Sut();

        Assert.IsType<CommitVersionResult.Created>(await CommitSizedAsync(sut, "a.bin", 'a', 15 * MB));
        Assert.IsType<CommitVersionResult.Created>(await CommitSizedAsync(sut, "b.bin", 'b', 1 * MB));

        var reached = Assert.Single(_events.Published.OfType<QuotaThresholdReached>());
        Assert.Equal(("space", _space.Id.Value, 80, 85 * MB, 100 * MB), (reached.ScopeType, reached.ScopeId, reached.Percent, reached.UsedBytes, reached.QuotaBytes));
        Assert.Equal(80, _counters.Warned[SpaceScope]);
    }

    [Fact]
    public async Task Filling_the_quota_exactly_publishes_100_and_a_user_quota_warns_the_user()
    {
        _userQuotas.Quotas[new UserId(_lucia)] = new UserQuota(new UserId(_lucia), 100 * MB);
        _counters.Used[UserScope(_lucia)] = 90 * MB;
        var sut = Sut();

        await CommitSizedAsync(sut, "a.bin", 'a', 10 * MB);

        var reached = Assert.Single(_events.Published.OfType<QuotaThresholdReached>());
        Assert.Equal(("user", _lucia, 100), (reached.ScopeType, reached.ScopeId, reached.Percent));
        Assert.Equal(100, _counters.Warned[UserScope(_lucia)]);
    }

    [Fact]
    public async Task A_version_without_any_quota_never_warns()
    {
        await CommitSizedAsync(Sut(), "a.bin", 'a', 10 * MB);

        Assert.Empty(_events.Published.OfType<QuotaThresholdReached>());
    }

    // Escenario: aviso del 100 % al rechazar
    [Fact]
    public async Task The_first_rejection_publishes_100_once_and_the_second_one_does_not()
    {
        _space.SetQuota(100 * MB, Now);
        _counters.Used[SpaceScope] = 95 * MB;
        _counters.Warned[SpaceScope] = 80;
        var sut = Sut();

        Assert.IsType<CommitVersionResult.QuotaExceeded>(await CommitSizedAsync(sut, "a.bin", 'a', 10 * MB));
        Assert.IsType<CommitVersionResult.QuotaExceeded>(await CommitSizedAsync(sut, "b.bin", 'b', 10 * MB));

        var reached = Assert.Single(_events.Published.OfType<QuotaThresholdReached>());
        Assert.Equal((100, 95 * MB, 100 * MB), (reached.Percent, reached.UsedBytes, reached.QuotaBytes));
        Assert.Equal(100, _counters.Warned[SpaceScope]);
        Assert.Equal(2, _audit.Records.Count(r => r.Action == StorageAuditActions.QuotaExceeded));
    }

    [Fact]
    public async Task The_100_percent_warning_of_a_rejection_is_stored_in_its_own_transaction_after_the_rollback()
    {
        _space.SetQuota(100 * MB, Now);
        _counters.Used[SpaceScope] = 95 * MB;
        var uow = new RecordingUnitOfWork(_uow);

        await CommitSizedAsync(Sut(uow), "a.bin", 'a', 10 * MB);

        // The commit transaction ended (rolled back) before the one that stores the warning started.
        Assert.Equal(["begin", "end:abort", "begin", "end:ok"], uow.Trace);
        Assert.Equal(100, _counters.Warned[SpaceScope]);
    }

    // Escenario: reemplazo sin versionado con la cuota llena
    [Fact]
    public async Task Replacing_with_versioning_off_in_a_full_space_charges_only_the_net_delta()
    {
        _versions.Overrides[_docs.Id] = VersioningPolicy.Create(false, null, null);
        var sut = Sut();
        await CommitSizedAsync(sut, "doc.txt", 'a', 10 * MB, mtime: T09);
        _counters.Used[SpaceScope] = 100 * MB;
        _space.SetQuota(100 * MB, Now);

        var same = await CommitSizedAsync(sut, "doc.txt", 'b', 10 * MB);
        var bigger = await CommitSizedAsync(sut, "doc.txt", 'c', 11 * MB, mtime: T10.AddHours(1));

        Assert.IsType<CommitVersionResult.Created>(same);
        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(bigger).Scope);
        Assert.Equal(100 * MB, _counters.Used[SpaceScope]);
        Assert.Equal(H('b'), Assert.Single(_versions.All).BlobHash);
    }

    [Fact]
    public async Task Replacing_a_version_of_another_author_releases_theirs_and_checks_the_new_authors_quota()
    {
        _versions.Overrides[_docs.Id] = VersioningPolicy.Create(false, null, null);
        var sut = Sut();
        await CommitSizedAsync(sut, "doc.txt", 'a', 10 * MB, _lucia, T09);
        _userQuotas.Quotas[new UserId(_pablo)] = new UserQuota(new UserId(_pablo), 20 * MB);
        _counters.Used[UserScope(_pablo)] = 15 * MB;

        // Pablo would reach 15 + 8 = 23 > 20: rejected even though the net change in the Space is negative.
        var rejected = await CommitSizedAsync(sut, "doc.txt", 'b', 8 * MB, _pablo);
        var accepted = await CommitSizedAsync(sut, "doc.txt", 'c', 5 * MB, _pablo);

        Assert.Equal("user", Assert.IsType<CommitVersionResult.QuotaExceeded>(rejected).Scope);
        Assert.IsType<CommitVersionResult.Created>(accepted);
        Assert.Equal(0, _counters.Used[UserScope(_lucia)]);
        Assert.Equal(20 * MB, _counters.Used[UserScope(_pablo)]);
        Assert.Equal(5 * MB, _counters.Used[SpaceScope]);
    }

    // Escenario: cuota por debajo del uso
    [Fact]
    public async Task A_quota_below_the_usage_rejects_any_new_version()
    {
        _counters.Used[SpaceScope] = 800 * MB;
        _space.SetQuota(500 * MB, Now);

        var result = await CommitSizedAsync(Sut(), "a.bin", 'a', 1);

        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
    }

    [Fact]
    public async Task Releasing_below_the_threshold_lowers_the_warned_threshold_without_publishing()
    {
        _versions.Overrides[_docs.Id] = VersioningPolicy.Create(false, null, null);
        var sut = Sut();
        await CommitSizedAsync(sut, "doc.txt", 'a', 60 * MB, mtime: T09);
        _space.SetQuota(100 * MB, Now);
        _counters.Warned[SpaceScope] = 80;
        _counters.Used[SpaceScope] = 85 * MB;

        await CommitSizedAsync(sut, "doc.txt", 'b', 10 * MB);

        Assert.Equal(35 * MB, _counters.Used[SpaceScope]);
        Assert.Null(_counters.Warned[SpaceScope]);
        Assert.Empty(_events.Published.OfType<QuotaThresholdReached>());
    }

    // Hallazgo 2: WarnedThreshold por encima del uso real no debe tapar el aviso del 80 %.
    [Fact]
    public async Task A_stored_100_percent_warning_left_by_a_rejection_at_half_usage_does_not_hide_the_next_80_percent_warning()
    {
        _space.SetQuota(100 * MB, Now);
        _counters.Used[SpaceScope] = 50 * MB;
        var sut = Sut();
        Assert.IsType<CommitVersionResult.QuotaExceeded>(await CommitSizedAsync(sut, "huge.bin", 'a', 60 * MB));
        Assert.Equal(100, _counters.Warned[SpaceScope]);
        _events.Published.Clear();

        Assert.IsType<CommitVersionResult.Created>(await CommitSizedAsync(sut, "b.bin", 'b', 35 * MB));

        var reached = Assert.Single(_events.Published.OfType<QuotaThresholdReached>());
        Assert.Equal((80, 85 * MB), (reached.Percent, reached.UsedBytes));
        Assert.Equal(80, _counters.Warned[SpaceScope]);
    }

    [Fact]
    public async Task Raising_the_quota_after_the_80_percent_warning_lets_the_warning_fire_again_at_the_new_80_percent()
    {
        _space.SetQuota(100 * MB, Now);
        _counters.Used[SpaceScope] = 70 * MB;
        var sut = Sut();
        Assert.IsType<CommitVersionResult.Created>(await CommitSizedAsync(sut, "a.bin", 'a', 15 * MB));
        _space.SetQuota(1000 * MB, Now);
        _events.Published.Clear();

        Assert.IsType<CommitVersionResult.Created>(await CommitSizedAsync(sut, "b.bin", 'b', 800 * MB));

        var reached = Assert.Single(_events.Published.OfType<QuotaThresholdReached>());
        Assert.Equal((80, 885 * MB, 1000 * MB), (reached.Percent, reached.UsedBytes, reached.QuotaBytes));
    }

    // Hallazgo 9: un fallo al avisar del 100 % no cambia el resultado.
    [Fact]
    public async Task A_failure_while_reporting_a_rejection_is_recorded_and_the_result_is_still_QuotaExceeded()
    {
        _space.SetQuota(100 * MB, Now);
        _counters.Used[SpaceScope] = 95 * MB;
        _counters.SetWarnedFault = new InvalidOperationException("connection reset");

        var result = await CommitSizedAsync(Sut(), "a.bin", 'a', 10 * MB);

        Assert.Equal("space", Assert.IsType<CommitVersionResult.QuotaExceeded>(result).Scope);
        var failed = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.QuotaWarningFailed);
        Assert.Equal((DeviceCloud.Audit.Contracts.AuditOutcome.Failed, _space.Id.Value), (failed.Outcome, failed.TargetId));
        Assert.DoesNotContain(_events.Published, e => e is QuotaThresholdReached);
    }

    [Fact]
    public async Task A_cancellation_while_reporting_a_rejection_is_not_swallowed()
    {
        _space.SetQuota(100 * MB, Now);
        _counters.Used[SpaceScope] = 95 * MB;
        _counters.SetWarnedFault = new OperationCanceledException();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommitSizedAsync(Sut(), "a.bin", 'a', 10 * MB));
    }

    [Fact]
    public async Task A_cancellation_after_the_commit_of_a_version_still_succeeds_audits_and_publishes()
    {
        Present(H('a'), 100);
        var uow = new CancellingUnitOfWork(_uow);

        var result = await Sut(uow).CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 100, T10), uow.Token);

        Assert.IsType<CommitVersionResult.Created>(result);
        Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.VersionCreated);
        Assert.Contains(_events.Published, e => e is NodeCreated);
        Assert.Contains(_events.Published, e => e is FileVersionCreated);
    }

    [Fact]
    public async Task A_cancellation_before_the_commit_of_a_version_leaves_nothing()
    {
        Present(H('a'), 100);
        var uow = new CancellingUnitOfWork(_uow, beforeCommit: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sut(uow).CommitVersionAsync(Principal(), Request(_docs, "a.jpg", H('a'), 100, T10), uow.Token));

        Assert.Empty(_versions.All);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task A_cancellation_after_the_quota_warning_is_stored_still_publishes_it()
    {
        _space.SetQuota(1000 * MB, Now);
        _counters.Used[SpaceScope] = 950 * MB;
        var uow = new CancellingUnitOfWork(_uow); // the refused write rolls back: the first commit is the stored warning

        var result = await CommitSizedAsync(Sut(uow), "big.bin", 'a', 100 * MB, ct: uow.Token);

        Assert.IsType<CommitVersionResult.QuotaExceeded>(result);
        Assert.Contains(_events.Published, e => e is QuotaThresholdReached);
    }
}

/// <summary>Records when each unit of work begins and ends (and whether an exception aborted it), delegating to a fake.</summary>
internal sealed class RecordingUnitOfWork(FakeUnitOfWork inner) : IStorageUnitOfWork
{
    public List<string> Trace { get; } = [];

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        Trace.Add("begin");
        try
        {
            var result = await inner.ExecuteAsync(work, ct);
            Trace.Add("end:ok");
            return result;
        }
        catch
        {
            Trace.Add("end:abort");
            throw;
        }
    }

    public Task<T> WithSavepointAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => inner.WithSavepointAsync(work, ct);
}
