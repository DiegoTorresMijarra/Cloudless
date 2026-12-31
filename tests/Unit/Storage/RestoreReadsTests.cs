using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Restore reads (issue 0183, storage.md 13.2).</summary>
public sealed class RestoreReadsTests
{
    private static readonly DateTimeOffset D0 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset Day(int day) => D0.AddDays(day);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeVersions _versions = new();
    private readonly Blobs _blobs = new();
    private readonly FakeAuditLog _audit = new();
    private readonly Policy _policy = new();
    private readonly Guid _lucia = Guid.NewGuid();
    private StorageSettingsSnapshot _settings = new();

    // Space "Lucía": Portátil (DeviceRoot) / Docs / { 2025 / b.txt, vacía, a.txt }, and Privado / secret.txt outside the DeviceRoot.
    private readonly Node _root;
    private readonly Node _portatil;
    private readonly Node _docs;
    private readonly Node _y2025;
    private readonly Node _empty;
    private readonly Node _a;
    private readonly Node _b;
    private readonly Node _private;
    private readonly Node _secret;

    public RestoreReadsTests()
    {
        _root = new TreeBuilder("Lucía").Root;
        _nodes.Nodes[_root.Id] = _root;
        _portatil = Add(_root, "Portátil", NodeKind.DeviceRoot);
        _docs = Add(_portatil, "Docs");
        _y2025 = Add(_docs, "2025");
        _empty = Add(_docs, "vacía");
        _a = Add(_docs, "a.txt", NodeKind.File);
        _b = Add(_y2025, "b.txt", NodeKind.File);
        _private = Add(_root, "Privado");
        _secret = Add(_private, "secret.txt", NodeKind.File);
    }

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var ancestors = new List<Node>();
        for (var id = parent.ParentId; id is { } p; id = _nodes.Nodes[p].ParentId)
            ancestors.Add(_nodes.Nodes[p]);
        var node = TreeBuilder.Child(parent, ancestors, name, kind);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private FileVersion AddVersion(Node file, string content, int uploadedDay, bool current = true, int? sourceDay = null)
    {
        if (current)
            for (var i = 0; i < _versions.All.Count; i++)
                if (_versions.All[i].NodeId == file.Id) _versions.All[i] = _versions.All[i] with { IsCurrent = false };
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        var hash = new BlobHash(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        _blobs.Objects[hash] = bytes;
        var version = new FileVersion(FileVersionId.New(), file.Id, hash, bytes.Length, Day(sourceDay ?? uploadedDay), Day(uploadedDay),
            new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, _lucia, new UserId(_lucia)), null, current);
        _versions.All.Add(version);
        return version;
    }

    private void Trash(Node node)
    {
        var pending = new Stack<Node>([node]);
        while (pending.TryPop(out var next))
        {
            _nodes.Nodes[next.Id].Trash(new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, _lucia, new UserId(_lucia)), node.Id, Day(20));
            foreach (var child in _nodes.Nodes.Values.Where(n => n.ParentId == next.Id && !n.IsTrashed))
                pending.Push(child);
        }
    }

    private RestoreReads Sut()
    {
        var time = new FakeTimeProvider(Day(30));
        var guard = new NodeAccessGuard(_policy, _audit, time);
        var content = new NodeContent(_nodes, _versions, _blobs, guard, _audit, time);
        return new RestoreReads(_nodes, _versions, new Tree(_nodes, _versions), new Snapshot(), new FixedStorageSettings(_settings), guard,
            _policy, _policy, new FakeCursorProtector(), _blobs, content);
    }

    private CurrentPrincipal User(Guid? id = null) =>
        new(PrincipalType.User, id ?? _lucia, id ?? _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private CurrentPrincipal Device()
    {
        var device = Guid.NewGuid();
        return new CurrentPrincipal(PrincipalType.Device, device, _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
    }

    private static readonly CancellationToken Ct = CancellationToken.None;

    private async Task<RestoreListingPage.Listed> List(Node node, bool recursive = true, DateTimeOffset? at = null, bool includeTrash = false,
        string? cursor = null, int limit = 100, CurrentPrincipal? principal = null) =>
        Assert.IsType<RestoreListingPage.Listed>(await Sut().ListAsync(principal ?? User(), node.Id.Value, recursive, at, includeTrash, cursor, limit, Ct));

    private async Task<List<RestoreEntry>> ListAll(Node node, int limit, bool includeTrash = false, List<int>? pageSizes = null)
    {
        var all = new List<RestoreEntry>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await List(node, includeTrash: includeTrash, cursor: cursor, limit: limit);
            Assert.True(page.Items.Count <= limit);
            pageSizes?.Add(page.Items.Count);
            all.AddRange(page.Items);
            cursor = page.NextCursor;
            Assert.True(++pages < 50, "The listing does not end.");
        } while (cursor is not null);
        return all;
    }

    [Fact]
    public async Task Resolves_a_path_from_the_DeviceRoot_and_lists_the_subtree_with_the_current_versions()
    {
        AddVersion(_a, "a1", 1, current: false);
        AddVersion(_a, "a2", 2, current: false);
        var a = AddVersion(_a, "a3", 3);
        var b = AddVersion(_b, "bee", 4);
        var device = Device();

        var resolved = Assert.IsType<RestoreResolveResult.Found>(await Sut().ResolvePathAsync(device, _portatil.Id.Value, ["docs"], false, Ct));
        Assert.Equal((_docs.Id.Value, StorageNodeKind.Folder, "Docs", false), (resolved.NodeId, resolved.Kind, resolved.Path, resolved.Trashed));
        var page = await List(_docs, principal: device);

        Assert.Equal(["", "2025", "2025/b.txt", "a.txt", "vacía"], page.Items.Select(i => i.RelativePath).Order(StringComparer.Ordinal));
        Assert.Null(page.NextCursor);
        var folderFirst = page.Items.Select(i => i.RelativePath).ToList();
        Assert.Equal("", folderFirst[0]);
        Assert.Equal("2025/b.txt", folderFirst[^1]);
        var entry = page.Items.Single(i => i.RelativePath == "a.txt");
        Assert.Equal((a.Id.Value, 2L, a.BlobHash.Value, Day(3), 3, false),
            (entry.VersionId!.Value, entry.Size!.Value, entry.Sha256!, entry.SourceMTime!.Value, entry.VersionCount!.Value, entry.Trashed));
        Assert.Equal(b.Id.Value, page.Items.Single(i => i.RelativePath == "2025/b.txt").VersionId);
        Assert.Null(page.Items.Single(i => i.RelativePath == "vacía").VersionId);
    }

    [Fact]
    public async Task Resolving_the_empty_path_gives_the_base_and_a_missing_or_invalid_segment_is_not_found()
    {
        var sut = Sut();
        var here = Assert.IsType<RestoreResolveResult.Found>(await sut.ResolvePathAsync(User(), _portatil.Id.Value, [], false, Ct));
        Assert.Equal((_portatil.Id.Value, StorageNodeKind.DeviceRoot, ""), (here.NodeId, here.Kind, here.Path));
        var file = Assert.IsType<RestoreResolveResult.Found>(await sut.ResolvePathAsync(User(), _portatil.Id.Value, ["Docs", "2025", "b.txt"], false, Ct));
        Assert.Equal((_b.Id.Value, StorageNodeKind.File, "Docs/2025/b.txt"), (file.NodeId, file.Kind, file.Path));
        Assert.IsType<RestoreResolveResult.NotFound>(await sut.ResolvePathAsync(User(), _portatil.Id.Value, ["Docs", "nope"], false, Ct));
        Assert.IsType<RestoreResolveResult.NotFound>(await sut.ResolvePathAsync(User(), _portatil.Id.Value, ["..", "Privado"], false, Ct));
        Assert.IsType<RestoreResolveResult.NotFound>(await sut.ResolvePathAsync(User(), Guid.NewGuid(), [], false, Ct));
    }

    [Fact]
    public async Task At_a_date_each_File_has_the_version_that_was_current_and_later_Files_do_not_appear()
    {
        AddVersion(_a, "v1", 1, current: false);
        var v2 = AddVersion(_a, "v2", 5, current: false);
        AddVersion(_a, "v3", 9);
        AddVersion(_b, "later", 8);

        var page = await List(_docs, at: Day(6));

        Assert.Equal(v2.Id.Value, page.Items.Single(i => i.RelativePath == "a.txt").VersionId);
        Assert.Equal(["", "2025", "a.txt", "vacía"], page.Items.Select(i => i.RelativePath).Order(StringComparer.Ordinal));
    }

    // Review of 0183: an older version is history, also when it comes from a listing with at.
    [Fact]
    public async Task Without_history_a_listing_shows_no_older_version_nor_how_many_there_are()
    {
        AddVersion(_a, "v1", 1, current: false);
        var v2 = AddVersion(_a, "v2", 9);
        var b = AddVersion(_b, "only", 1);
        _policy.DenyHistory = true;

        var past = await List(_docs, at: Day(6), principal: Device());
        var now = await List(_docs, principal: Device());
        var file = await List(_a, at: Day(6), principal: Device());

        Assert.DoesNotContain(past.Items, i => i.RelativePath == "a.txt");
        Assert.Equal((b.Id.Value, 1), past.Items.Where(i => i.RelativePath == "2025/b.txt").Select(i => (i.VersionId!.Value, i.VersionCount!.Value)).Single());
        Assert.Equal((v2.Id.Value, 1), now.Items.Where(i => i.RelativePath == "a.txt").Select(i => (i.VersionId!.Value, i.VersionCount!.Value)).Single());
        Assert.Empty(file.Items);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task At_a_date_the_order_key_decides_among_the_versions_uploaded_until_then()
    {
        // The second upload has an older source date than the first: the key (SourceMTime, UploadedAt, Id) keeps the first one.
        var newer = AddVersion(_a, "newer", 2, sourceDay: 4);
        AddVersion(_a, "older", 3, current: false, sourceDay: 1);

        var page = await List(_a, at: Day(10));

        var entry = Assert.Single(page.Items);
        Assert.Equal(("", newer.Id.Value), (entry.RelativePath, entry.VersionId!.Value));
    }

    [Fact]
    public async Task A_trashed_folder_is_not_resolved_nor_listed_without_includeTrash()
    {
        AddVersion(_a, "a", 1);
        AddVersion(_b, "b", 1);
        Trash(_y2025);

        Assert.IsType<RestoreResolveResult.NotFound>(await Sut().ResolvePathAsync(User(), _portatil.Id.Value, ["Docs", "2025"], false, Ct));
        Assert.Equal(["", "a.txt", "vacía"], (await List(_docs)).Items.Select(i => i.RelativePath).Order(StringComparer.Ordinal));
        Assert.IsType<RestoreListingPage.NotFound>(await Sut().ListAsync(User(), _y2025.Id.Value, true, null, false, null, 10, Ct));
        Assert.IsType<RestoreVersionsResult.NotFound>(await Sut().ListVersionsAsync(User(), _b.Id.Value, false, Ct));
    }

    [Fact]
    public async Task With_includeTrash_trashed_Nodes_are_marked_their_content_is_readable_and_they_stay_trashed()
    {
        var b = AddVersion(_b, "trashed b", 1);
        Trash(_y2025);

        var resolved = Assert.IsType<RestoreResolveResult.Found>(await Sut().ResolvePathAsync(User(), _portatil.Id.Value, ["Docs", "2025"], true, Ct));
        Assert.True(resolved.Trashed);
        var page = await List(_docs, includeTrash: true);
        var folder = page.Items.Single(i => i.RelativePath == "2025");
        Assert.Equal((true, (DateTimeOffset?)Day(20)), (folder.Trashed, folder.TrashedAt));
        Assert.True(page.Items.Single(i => i.RelativePath == "2025/b.txt").Trashed);
        Assert.False(page.Items.Single(i => i.RelativePath == "vacía").Trashed);

        var read = Assert.IsType<VersionReadResult.Found>(await Sut().OpenVersionAsync(User(), b.Id.Value, Ct));
        Assert.Equal((_b.Id.Value, 9L, b.BlobHash.Value, true), (read.NodeId, read.Size, read.ContentHash, read.Trashed));
        Assert.Equal("trashed b", await Text(await read.OpenRead(null, Ct)));
        Assert.Equal("shed", await Text(await read.OpenRead(new VersionRange(3, 4), Ct)));
        Assert.True(_nodes.Nodes[_b.Id].IsTrashed);
        Assert.True(Assert.IsType<RestoreVersionsResult.Found>(await Sut().ListVersionsAsync(User(), _b.Id.Value, true, Ct)).Trashed);
    }

    [Theory]
    [InlineData(PrincipalType.User)]
    [InlineData(PrincipalType.Device)]
    [InlineData(PrincipalType.Token)]
    public async Task With_read_but_no_history_only_the_current_version_is_seen(PrincipalType type)
    {
        var old = AddVersion(_a, "old", 1, current: false);
        var current = AddVersion(_a, "current", 2);
        _policy.DenyHistory = true;
        var principal = type switch
        {
            PrincipalType.Device => Device(),
            PrincipalType.Token => new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa),
            _ => User(),
        };

        var listed = Assert.IsType<RestoreVersionsResult.Found>(await Sut().ListVersionsAsync(principal, _a.Id.Value, false, Ct));
        Assert.Equal([current.Id.Value], listed.Versions.Select(v => v.VersionId));
        Assert.Empty(_audit.Records);
        Assert.IsType<VersionReadResult.Found>(await Sut().OpenVersionAsync(principal, current.Id.Value, Ct));
        Assert.IsType<VersionReadResult.NotFound>(await Sut().OpenVersionAsync(principal, old.Id.Value, Ct));

        var denied = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied, (Guid?)_a.Id.Value), (denied.Action, denied.Outcome, denied.NodeId));
        Assert.Equal("history", denied.Details["action"]);
    }

    [Fact]
    public async Task With_history_every_version_is_listed_newest_first()
    {
        var old = AddVersion(_a, "old", 1, current: false);
        var current = AddVersion(_a, "current", 2);

        var listed = Assert.IsType<RestoreVersionsResult.Found>(await Sut().ListVersionsAsync(User(), _a.Id.Value, false, Ct));

        Assert.Equal((_a.Id.Value, false), (listed.NodeId, listed.Trashed));
        Assert.Equal([current.Id.Value, old.Id.Value], listed.Versions.Select(v => v.VersionId));
        var first = listed.Versions[0];
        Assert.Equal((7L, current.BlobHash.Value, Day(2), Day(2), true, (Guid?)null),
            (first.Size, first.Sha256, first.SourceMTime, first.UploadedAt, first.IsCurrent, first.DeviceId));
        Assert.IsType<RestoreVersionsResult.NotFound>(await Sut().ListVersionsAsync(User(), _docs.Id.Value, false, Ct));
    }

    [Fact]
    public async Task What_the_principal_cannot_read_is_not_found_and_the_denial_is_audited()
    {
        var secret = AddVersion(_secret, "secret", 1);
        _policy.Unreadable.UnionWith([_root.Id.Value, _private.Id.Value, _secret.Id.Value]);
        var device = Device();

        Assert.IsType<VersionReadResult.NotFound>(await Sut().OpenVersionAsync(device, secret.Id.Value, Ct));
        var denied = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied, (Guid?)_secret.Id.Value), (denied.Action, denied.Outcome, denied.NodeId));
        Assert.Equal("read", denied.Details["action"]);

        Assert.IsType<RestoreResolveResult.NotFound>(await Sut().ResolvePathAsync(device, _private.Id.Value, [], false, Ct));
        Assert.IsType<RestoreListingPage.NotFound>(await Sut().ListAsync(device, _private.Id.Value, true, null, false, null, 10, Ct));
        Assert.IsType<RestoreVersionsResult.NotFound>(await Sut().ListVersionsAsync(device, _secret.Id.Value, false, Ct));
        Assert.Equal(4, _audit.Records.Count);
        Assert.All(_audit.Records, r => Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied), (r.Action, r.Outcome)));
    }

    [Fact]
    public async Task A_folder_without_read_cuts_its_subtree_and_an_unreadable_segment_is_not_found()
    {
        AddVersion(_a, "a", 1);
        AddVersion(_b, "b", 1);
        _policy.Unreadable.Add(_y2025.Id.Value); // b.txt itself stays readable

        Assert.Equal(["", "a.txt", "vacía"], (await ListAll(_docs, 2)).Select(i => i.RelativePath).Order(StringComparer.Ordinal));
        Assert.Empty(_audit.Records);
        Assert.IsType<RestoreResolveResult.NotFound>(await Sut().ResolvePathAsync(User(), _portatil.Id.Value, ["Docs", "2025", "b.txt"], false, Ct));
        Assert.Equal(StorageAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task Pages_of_a_recursive_listing_cover_everything_once_in_a_stable_order()
    {
        AddVersion(_a, "a", 1);
        AddVersion(_b, "b", 1);
        var whole = (await List(_portatil)).Items.Select(i => i.RelativePath).ToList();

        var paged = (await ListAll(_portatil, 2)).Select(i => i.RelativePath).ToList();

        Assert.Equal(6, whole.Count);
        Assert.Equal(whole, paged);
    }

    [Fact]
    public async Task Without_recursive_only_the_direct_children_are_listed_and_a_File_gives_only_itself()
    {
        AddVersion(_a, "a", 1);

        Assert.Equal(["2025", "a.txt", "vacía"], (await List(_docs, recursive: false)).Items.Select(i => i.RelativePath).Order(StringComparer.Ordinal));
        var self = Assert.Single((await List(_a)).Items);
        Assert.Equal(("", StorageNodeKind.File), (self.RelativePath, self.Kind));
    }

    [Fact]
    public async Task At_the_scan_limit_a_page_is_incomplete_and_has_a_cursor()
    {
        var files = Enumerable.Range(0, 6).Select(i => Add(_empty, $"f{i}.txt", NodeKind.File)).ToList();
        for (var i = 0; i < files.Count; i++)
            AddVersion(files[i], $"c{i}", i == 5 ? 1 : 9);
        _settings = new StorageSettingsSnapshot { RestoreListingMaxScan = 2 };

        var first = Assert.IsType<RestoreListingPage.Listed>(await Sut().ListAsync(User(), _empty.Id.Value, false, Day(5), false, null, 3, Ct));
        Assert.Empty(first.Items);
        Assert.NotNull(first.NextCursor);

        var found = new List<string>();
        var cursor = first.NextCursor;
        for (var i = 0; cursor is not null && i < 10; i++)
        {
            var page = Assert.IsType<RestoreListingPage.Listed>(await Sut().ListAsync(User(), _empty.Id.Value, false, Day(5), false, cursor, 3, Ct));
            found.AddRange(page.Items.Select(x => x.RelativePath));
            cursor = page.NextCursor;
        }
        Assert.Null(cursor);
        Assert.Equal(["f5.txt"], found);
    }

    [Fact]
    public async Task A_tampered_cursor_or_one_of_another_query_is_invalid()
    {
        var caller = User();
        var cursor = (await List(_docs, limit: 2, principal: caller)).NextCursor;
        Assert.NotNull(cursor);
        var tampered = 'x' + cursor[1..];

        Assert.IsType<RestoreListingPage.InvalidCursor>(await Sut().ListAsync(caller, _docs.Id.Value, true, null, false, tampered, 2, Ct));
        Assert.IsType<RestoreListingPage.InvalidCursor>(await Sut().ListAsync(caller, _docs.Id.Value, true, null, true, cursor, 2, Ct));
        Assert.IsType<RestoreListingPage.InvalidCursor>(await Sut().ListAsync(User(Guid.NewGuid()), _docs.Id.Value, true, null, false, cursor, 2, Ct));
    }

    [Fact]
    public async Task A_version_whose_Blob_is_not_in_the_engine_is_BlobMissing_and_audited()
    {
        var a = AddVersion(_a, "gone", 1);
        _blobs.Objects.Clear();

        Assert.IsType<VersionReadResult.BlobMissing>(await Sut().OpenVersionAsync(User(), a.Id.Value, Ct));

        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.GcBlobMissing, AuditOutcome.Failed, (Guid?)_a.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.IsType<VersionReadResult.NotFound>(await Sut().OpenVersionAsync(User(), Guid.NewGuid(), Ct));
    }

    private static async Task<string> Text(Stream stream)
    {
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    /// <summary>Allows everything except <c>read</c> of <see cref="Unreadable"/> and, with <see cref="DenyHistory"/>, <c>history</c>.</summary>
    private sealed class Policy : IAuthorizationService, IAuthorizationQueries
    {
        public HashSet<Guid> Unreadable { get; } = [];
        public bool DenyHistory { get; set; }

        private AuthorizationDecision Decide(string action, Guid nodeId) =>
            (action == NodeActions.Read && Unreadable.Contains(nodeId)) || (action == NodeActions.History && DenyHistory)
                ? new AuthorizationDecision.Denied(DenialReason.NotPermitted)
                : new AuthorizationDecision.Allowed(false) { Basis = DecisionBasis.Acl };

        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult(Decide(action, nodeId));

        public Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
            throw new NotSupportedException();

    public Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(
            CurrentPrincipal principal, string action, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, AuthorizationDecision>>(nodeIds.ToDictionary(id => id, id => Decide(action, id)));
    }

    private sealed class Snapshot : IStorageReadSnapshot
    {
        public Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
    }

    private sealed class Tree(FakeNodeRepository nodes, FakeVersions versions) : IRestoreTreeReads
    {
        private int? DepthUnder(Node node, NodeId root)
        {
            var depth = 0;
            for (var current = node; current.ParentId is { } parent; current = nodes.Nodes[parent])
            {
                depth++;
                if (parent == root) return depth;
            }
            return null;
        }

        private static (int, Guid, string, Guid) Key(RestoreCandidate c) =>
            (c.Depth, c.Node.ParentId!.Value.Value, c.Node.Name.NormalizedName, c.Node.Id.Value);

        public Task<IReadOnlyList<RestoreCandidate>> ListSubtreeAsync(NodeId rootId, int maxDepth, bool includeTrash, RestorePosition? after, int take,
            CancellationToken ct)
        {
            var all = nodes.Nodes.Values
                .Select(n => (Node: n, Depth: DepthUnder(n, rootId)))
                .Where(x => x.Depth is { } d && d <= maxDepth && (includeTrash || !x.Node.IsTrashed))
                .Select(x => new RestoreCandidate(x.Node, x.Depth!.Value))
                .OrderBy(Key)
                .Where(c => after is null || Comparer<(int, Guid, string, Guid)>.Default.Compare(Key(c), (after.Depth, after.ParentId, after.NormalizedName, after.Id)) > 0)
                .Take(take).ToList();
            return Task.FromResult<IReadOnlyList<RestoreCandidate>>(all);
        }

        public Task<IReadOnlyList<Node>> ListAncestorsWithinAsync(NodeId rootId, IReadOnlyCollection<NodeId> nodeIds, CancellationToken ct)
        {
            var found = new Dictionary<NodeId, Node>();
            foreach (var id in nodeIds)
                for (var parent = nodes.Nodes[id].ParentId; parent is { } p && p != rootId; parent = nodes.Nodes[p].ParentId)
                    found[p] = nodes.Nodes[p];
            return Task.FromResult<IReadOnlyList<Node>>([.. found.Values]);
        }

        public Task<IReadOnlyList<Node>> FindChildrenAsync(NodeId parentId, string normalizedName, bool includeTrash, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Node>>(nodes.Nodes.Values
                .Where(n => n.ParentId == parentId && n.Name.NormalizedName == normalizedName && (includeTrash || !n.IsTrashed))
                .OrderBy(n => n.IsTrashed).ThenByDescending(n => n.TrashedAt).ToList());

        public Task<IReadOnlyList<FileVersion>> ListVersionsManyAsync(IReadOnlyCollection<NodeId> fileIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FileVersion>>(versions.All.Where(v => fileIds.Contains(v.NodeId)).ToList());
    }

    private sealed class Blobs : IBlobStore
    {
        public Dictionary<BlobHash, byte[]> Objects { get; } = [];

        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Objects.ContainsKey(hash));
        public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct)
        {
            if (!Objects.TryGetValue(hash, out var bytes))
                throw new BlobNotFoundException(hash);
            var slice = range is { } r ? bytes.AsSpan((int)r.Offset, (int)Math.Min(r.Length, bytes.Length - r.Offset)).ToArray() : bytes;
            return Task.FromResult<Stream>(new MemoryStream(slice));
        }

        public Task DeleteAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
