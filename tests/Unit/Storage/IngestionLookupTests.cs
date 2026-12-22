using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>The reads of the ingestion facade over the fakes: the same rules as the SQL (active Nodes, normalized names, current Version, one call per batch).</summary>
internal sealed class FakeIngestionReads(FakeNodeRepository nodes, FakeVersions versions) : IIngestionReads
{
    public int ResolveCalls { get; private set; }
    public int CountCalls { get; private set; }

    public Task<IReadOnlyList<PathMatch?>> ResolveActivePathsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct)
    {
        ResolveCalls++;
        var found = new List<PathMatch?>();
        foreach (var path in normalizedPaths)
        {
            Node? current = nodes.Nodes.GetValueOrDefault(baseNode);
            foreach (var segment in path)
            {
                var parent = current;
                current = parent is null ? null : nodes.Nodes.Values.FirstOrDefault(n => n.ParentId == parent.Id && n.State == NodeState.Active && n.Name.NormalizedName == segment);
            }
            found.Add(current is null || path.Count == 0 ? null : new PathMatch(current.Id, current.Kind, versions.All.FirstOrDefault(v => v.NodeId == current.Id && v.IsCurrent)));
        }
        return Task.FromResult<IReadOnlyList<PathMatch?>>(found);
    }

    public Task<IReadOnlyList<IReadOnlyList<PathMatch>>> ResolveActivePathChainsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct) => throw new NotSupportedException();

    public Task<bool> HasVersionUploadedByAsync(BlobHash hash, UserId user, CancellationToken ct) =>
        Task.FromResult(versions.All.Any(v => v.BlobHash == hash && v.UploadedByUserId == user));

    public Task<long> CountActiveFilesUnderAsync(NodeId node, CancellationToken ct)
    {
        CountCalls++;
        return Task.FromResult((long)nodes.Nodes.Values.Count(n => n.Kind == NodeKind.File && n.State == NodeState.Active && n.Id != node
            && nodes.GetAncestorsAsync(n.Id, ct).Result.Any(a => a.Node.Id == node)));
    }
}

/// <summary>Issue 0103 (storage.md 3.3, 6.4, 6.7), application layer (ADR-0017): path lookup, linkability, scoped trash, count and name validation.</summary>
public class IngestionLookupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeIngestionReads _reads;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Node _root;
    private readonly StorageIngestion _sut;
    private readonly Guid _lucia = Guid.NewGuid();
    private readonly CurrentPrincipal _principal;

    public IngestionLookupTests()
    {
        _principal = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(_lucia), null, null, 30, Now);
        _root = root;
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _reads = new FakeIngestionReads(_nodes, _versions);
        var uow = new FakeUnitOfWork();
        var settings = new FixedStorageSettings();
        var guard = new NodeAccessGuard(_authorization, _audit, _time);
        var useCases = new NodeUseCases(_nodes, _spaces, _versions, _versions, uow, settings, guard, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        var trash = new NodeTrash(_nodes, _spaces, uow, settings, guard, _authorization, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        _sut = new StorageIngestion(_nodes, useCases, trash, guard, _spaces, _versions, _versions, _blobs, new FakeBlobStore(), new FakeUsageCounters(), new FakeUserQuotas(),
            new FakeQuotaReservations(), uow, settings, _audit, _events, _reads, _time);
    }

    private Node Add(Node parent, string name, NodeKind kind = NodeKind.Folder)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private static BlobHash H(char c) => new(new string(c, 64));

    private FileVersion Version(Node file, char hash, Guid? by = null, bool current = true, long size = 10) =>
        Add(new FileVersion(FileVersionId.New(), file.Id, H(hash), size, Now.AddMinutes(-5), Now, PrincipalRef.ForUser(new UserId(by ?? _lucia)), null, current));

    private FileVersion Add(FileVersion version)
    {
        _versions.All.Add(version);
        return version;
    }

    // ---- GetCurrentFilesAsync ----

    // Escenario: consultar rutas
    [Fact]
    public async Task A_path_to_an_active_file_gives_its_current_version()
    {
        var year = Add(Add(_root, "2026"), "Fotos");
        var file = Add(year, "a.jpg", NodeKind.File);
        Version(file, 'b', current: false, size: 5);
        var current = Version(file, 'a', size: 42);

        var result = await _sut.GetCurrentFilesAsync(_root.Id.Value, ["2026/Fotos/a.jpg"], default);

        Assert.Equal(new PathLookup.File(file.Id.Value, H('a').Value, 42, current.SourceMTime), Assert.Single(result));
    }

    [Fact]
    public async Task A_path_with_other_case_or_composition_finds_the_file_by_its_normalized_name()
    {
        var year = Add(_root, "2026");
        var file = Add(year, "Foto.jpg", NodeKind.File);
        Version(file, 'a');

        var result = await _sut.GetCurrentFilesAsync(_root.Id.Value, ["2026/FOTO.jpg"], default);

        Assert.Equal(file.Id.Value, Assert.IsType<PathLookup.File>(Assert.Single(result)).NodeId);
    }

    [Fact]
    public async Task A_missing_path_is_missing_and_a_folder_is_not_a_file()
    {
        Add(_root, "Fotos");

        var result = await _sut.GetCurrentFilesAsync(_root.Id.Value, ["Fotos/nada.jpg", "Fotos", "", "a/../b"], default);

        Assert.Equal(new PathLookup[] { new PathLookup.Missing(), new PathLookup.NotAFile("Folder"), new PathLookup.Missing(), new PathLookup.Missing() }, result);
    }

    [Fact]
    public async Task The_paths_are_answered_in_order_and_with_one_query_for_all()
    {
        var a = Add(_root, "a.txt", NodeKind.File);
        Version(a, 'a');

        var result = await _sut.GetCurrentFilesAsync(_root.Id.Value, ["b.txt", "a.txt", "c.txt"], default);

        Assert.Equal([typeof(PathLookup.Missing), typeof(PathLookup.File), typeof(PathLookup.Missing)], result.Select(r => r.GetType()));
        Assert.Equal(1, _reads.ResolveCalls);
    }

    [Fact]
    public async Task A_trashed_file_and_an_unknown_or_trashed_base_are_missing()
    {
        var gone = Add(_root, "gone.txt", NodeKind.File);
        Version(gone, 'a');
        gone.Trash(PrincipalRef.ForUser(new UserId(_lucia)), gone.Id, Now);
        var folder = Add(_root, "Old");
        var inside = Add(folder, "x.txt", NodeKind.File);
        Version(inside, 'b');
        folder.Trash(PrincipalRef.ForUser(new UserId(_lucia)), folder.Id, Now);

        Assert.IsType<PathLookup.Missing>(Assert.Single(await _sut.GetCurrentFilesAsync(_root.Id.Value, ["gone.txt"], default)));
        Assert.IsType<PathLookup.Missing>(Assert.Single(await _sut.GetCurrentFilesAsync(Guid.NewGuid(), ["x.txt"], default)));
        Assert.IsType<PathLookup.Missing>(Assert.Single(await _sut.GetCurrentFilesAsync(_root.Id.Value, ["Old/x.txt"], default)));
    }

    [Fact]
    public async Task More_than_one_thousand_paths_are_rejected_and_one_thousand_are_not()
    {
        await _sut.GetCurrentFilesAsync(_root.Id.Value, Enumerable.Range(0, 1000).Select(i => $"f{i}").ToList(), default);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _sut.GetCurrentFilesAsync(_root.Id.Value, Enumerable.Range(0, 1001).Select(i => $"f{i}").ToList(), default));
    }

    // ---- IsBlobLinkableAsync ----

    // Escenario: enlazar con prueba de posesión
    [Fact]
    public async Task A_present_blob_is_linkable_by_a_user_who_uploaded_a_version_with_that_hash()
    {
        _blobs.Rows[H('a')] = new BlobRecord(H('a'), 10, Now, Now, 0, BlobState.Present, null, null);
        Version(Add(_root, "a.txt", NodeKind.File), 'a');

        Assert.True(await _sut.IsBlobLinkableAsync(H('a').Value, _lucia, default));
        Assert.False(await _sut.IsBlobLinkableAsync(H('a').Value, Guid.NewGuid(), default));
    }

    [Theory]
    [InlineData(BlobState.Deleting)]
    [InlineData(BlobState.Pending)]
    public async Task A_blob_that_is_not_present_is_not_linkable_even_with_a_version(BlobState state)
    {
        _blobs.Rows[H('a')] = new BlobRecord(H('a'), 10, Now, Now, 0, state, null, null);
        Version(Add(_root, "a.txt", NodeKind.File), 'a');

        Assert.False(await _sut.IsBlobLinkableAsync(H('a').Value, _lucia, default));
    }

    [Fact]
    public async Task An_unknown_blob_or_an_invalid_hash_is_not_linkable()
    {
        Assert.False(await _sut.IsBlobLinkableAsync(H('c').Value, _lucia, default));
        Assert.False(await _sut.IsBlobLinkableAsync("not-a-hash", _lucia, default));
    }

    // ---- TrashFileUnderAsync ----

    private (Node Photos, Node File) PhotosWithFile()
    {
        var photos = Add(_root, "Fotos");
        var file = Add(photos, "a.jpg", NodeKind.File);
        Version(file, 'a');
        return (photos, file);
    }

    // Escenario: papelera acotada
    [Fact]
    public async Task A_file_below_the_ancestor_goes_to_the_trash_with_the_audit_and_the_event_of_trash()
    {
        var (photos, file) = PhotosWithFile();

        var result = await _sut.TrashFileUnderAsync(_principal, file.Id.Value, photos.Id.Value, default);

        Assert.Equal(new TrashFileResult.Trashed(file.Id.Value, 1), result);
        Assert.Equal(NodeState.Trashed, _nodes.Nodes[file.Id].State);
        Assert.Equal(["tree", $"subtree:{file.Id.Value:D}"], _nodes.Locks);
        Assert.Equal([(NodeActions.Delete, file.Id.Value)], _authorization.Checked);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.NodeTrashed, AuditOutcome.Succeeded, file.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.IsType<NodeTrashed>(Assert.Single(_events.Published));
    }

    [Fact]
    public async Task A_file_moved_out_of_the_ancestor_while_waiting_for_the_locks_is_outside_the_ancestor_and_stays_active()
    {
        var (photos, file) = PhotosWithFile();
        var others = Add(_root, "Otros");
        _nodes.OnLock = _ => _nodes.MoveAsync(file.Id, others.Id, file.Name, default).GetAwaiter().GetResult();

        var result = await _sut.TrashFileUnderAsync(_principal, file.Id.Value, photos.Id.Value, default);

        Assert.IsType<TrashFileResult.OutsideAncestor>(result);
        Assert.Equal((NodeState.Active, others.Id), (_nodes.Nodes[file.Id].State, _nodes.Nodes[file.Id].ParentId));
        Assert.DoesNotContain(_nodes.Writes, w => w.StartsWith("trash", StringComparison.Ordinal));
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task A_file_that_is_not_below_the_ancestor_at_the_start_is_outside_it_without_taking_locks()
    {
        var (_, file) = PhotosWithFile();
        var others = Add(_root, "Otros");

        Assert.IsType<TrashFileResult.OutsideAncestor>(await _sut.TrashFileUnderAsync(_principal, file.Id.Value, others.Id.Value, default));
        Assert.IsType<TrashFileResult.OutsideAncestor>(await _sut.TrashFileUnderAsync(_principal, file.Id.Value, file.Id.Value, default));
        Assert.IsType<TrashFileResult.OutsideAncestor>(await _sut.TrashFileUnderAsync(_principal, file.Id.Value, Guid.NewGuid(), default));
        Assert.Empty(_nodes.Locks);
        Assert.Equal(NodeState.Active, _nodes.Nodes[file.Id].State);
    }

    [Fact]
    public async Task A_folder_is_not_a_file_and_an_unknown_node_is_not_found()
    {
        var (photos, _) = PhotosWithFile();
        var sub = Add(photos, "Sub");

        Assert.IsType<TrashFileResult.NotAFile>(await _sut.TrashFileUnderAsync(_principal, sub.Id.Value, photos.Id.Value, default));
        Assert.IsType<TrashFileResult.NotFound>(await _sut.TrashFileUnderAsync(_principal, Guid.NewGuid(), photos.Id.Value, default));
        Assert.Equal(NodeState.Active, _nodes.Nodes[sub.Id].State);
        Assert.Empty(_nodes.Locks);
    }

    [Fact]
    public async Task A_file_already_in_the_trash_is_reported_and_not_audited_again()
    {
        var (photos, file) = PhotosWithFile();
        file.Trash(PrincipalRef.ForUser(new UserId(_lucia)), file.Id, Now);

        Assert.IsType<TrashFileResult.AlreadyInTrash>(await _sut.TrashFileUnderAsync(_principal, file.Id.Value, photos.Id.Value, default));
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_file_trashed_by_another_request_while_waiting_for_the_locks_is_already_in_the_trash()
    {
        var (photos, file) = PhotosWithFile();
        _nodes.OnLock = _ => _nodes.Nodes[file.Id].Trash(PrincipalRef.ForUser(new UserId(_lucia)), file.Id, Now);

        Assert.IsType<TrashFileResult.AlreadyInTrash>(await _sut.TrashFileUnderAsync(_principal, file.Id.Value, photos.Id.Value, default));
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task Without_delete_on_the_file_it_is_denied_audited_and_untouched()
    {
        var (photos, file) = PhotosWithFile();
        _authorization.Denied.Add((NodeActions.Delete, file.Id.Value));

        var result = await _sut.TrashFileUnderAsync(_principal, file.Id.Value, photos.Id.Value, default);

        Assert.IsType<TrashFileResult.Denied>(result);
        Assert.Equal(NodeState.Active, _nodes.Nodes[file.Id].State);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, record.Action);
        Assert.Empty(_events.Published);
        Assert.Empty(_nodes.Locks);
    }

    [Fact]
    public async Task When_the_locks_cannot_be_taken_the_result_is_busy()
    {
        var (photos, file) = PhotosWithFile();
        var uow = new BusyUnitOfWork();
        var settings = new FixedStorageSettings();
        var guard = new NodeAccessGuard(_authorization, _audit, _time);
        var trash = new NodeTrash(_nodes, _spaces, uow, settings, guard, _authorization, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        var useCases = new NodeUseCases(_nodes, _spaces, _versions, _versions, uow, settings, guard, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        var sut = new StorageIngestion(_nodes, useCases, trash, guard, _spaces, _versions, _versions, _blobs, new FakeBlobStore(), new FakeUsageCounters(), new FakeUserQuotas(),
            new FakeQuotaReservations(), uow, settings, _audit, _events, _reads, _time);

        Assert.IsType<TrashFileResult.Busy>(await sut.TrashFileUnderAsync(_principal, file.Id.Value, photos.Id.Value, default));
        Assert.Equal(1, uow.Calls);
    }

    // ---- CountActiveFilesUnderAsync ----

    // Escenario: contar archivos activos bajo un Nodo
    [Fact]
    public async Task The_count_includes_nested_files_and_excludes_trashed_files_and_folders()
    {
        var folder = Add(_root, "Carpeta");
        Add(folder, "1", NodeKind.File);
        Add(folder, "2", NodeKind.File);
        Add(folder, "3", NodeKind.File);
        var sub = Add(folder, "Sub");
        Add(sub, "4", NodeKind.File);
        Add(sub, "5", NodeKind.File);
        Add(folder, "6", NodeKind.File).Trash(PrincipalRef.ForUser(new UserId(_lucia)), folder.Id, Now);

        Assert.Equal(5, await _sut.CountActiveFilesUnderAsync(folder.Id.Value, default));
        Assert.Equal(0, await _sut.CountActiveFilesUnderAsync(Add(_root, "Vacia").Id.Value, default));
    }

    [Fact]
    public async Task The_count_of_an_unknown_node_is_zero_without_locks()
    {
        Assert.Equal(0, await _sut.CountActiveFilesUnderAsync(Guid.NewGuid(), default));
        Assert.Empty(_nodes.Locks);
        Assert.Empty(_authorization.Checked);
    }

    // ---- ValidateName ----

    // Escenario: validar un nombre
    [Fact]
    public void A_valid_name_gives_its_normalized_form()
    {
        Assert.Equal(new NameValidationResult.Ok("FOTO.JPG"), _sut.ValidateName("Foto.jpg"));
        Assert.Equal(new NameValidationResult.Ok(NodeName.Normalize("Café")), _sut.ValidateName("Café".Replace("é", "é")));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a\u0001b")]
    public void An_invalid_name_gives_invalid_name(string name)
    {
        Assert.Equal(new NameValidationResult.Invalid(StorageErrorCodes.InvalidName), _sut.ValidateName(name));
    }
}
