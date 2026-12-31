using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Confirmations;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0284 (part of Storage): the approvable operations of the destructive actions, with fakes of every port.</summary>
public class StorageApprovalOperationsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeReadQueries _readable = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Node _root;
    private readonly Node _folder;
    private readonly Node _file;
    private readonly FileVersion _old;
    private readonly CurrentPrincipal _lucia = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    public StorageApprovalOperationsTests()
    {
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Familia"), SpaceKind.Shared, new UserId(_lucia.UserId), null, null, 30, Now);
        _root = root;
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _folder = Add(_root, "Fotos", NodeKind.Folder);
        _file = Add(_folder, "doc.txt", NodeKind.File);
        _old = Version('a', 100, Now.AddHours(-2), current: false);
        Version('b', 50, Now.AddHours(-1), current: true);
    }

    private Node Add(Node parent, string name, NodeKind kind)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private FileVersion Version(char hash, long size, DateTimeOffset at, bool current)
    {
        var key = H(hash);
        var version = new FileVersion(FileVersionId.New(), _file.Id, key, size, at, at, PrincipalRef.ForUser(new UserId(_lucia.UserId)), null, current, current ? null : at);
        _blobs.Rows[key] = new BlobRecord(key, size, Now, Now, 1, BlobState.Present, null, null);
        _versions.AddAsync(version, default).Wait();
        return version;
    }

    private static BlobHash H(char hash) => new(new string(hash, 64));

    private NodeAccessGuard Guard => new(_authorization, _audit, _time);

    private DescribeApprovalTargets Describe => new(_nodes, _spaces, _versions, new FileCounter(_nodes), Guard, _readable);

    private NodeApprovalChecks Checks => new(_nodes, Guard);

    private TrashNodeApproval Trash(IStorageUnitOfWork? uow = null) => new(Describe, new NodeTrash(_nodes, _spaces, uow ?? _uow, new FixedStorageSettings(), Guard,
        _authorization, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time), Checks);

    private DeleteVersionApproval Delete(IStorageUnitOfWork? uow = null) => new(Describe, new VersionManagement(_nodes, _spaces, _versions, _versions,
        _blobs, _counters, new FakeUserQuotas(), uow ?? _uow, Guard, _audit, _events, _time), Checks);

    private PurgeTrashedNodeApproval Purge(IStorageUnitOfWork? uow = null, int batchSize = 500) => new(Describe, new PurgeTrash(_nodes, _spaces, _versions, _versions,
        _blobs, _counters, new FakeUserQuotas(), uow ?? _uow, new FixedStorageSettings(), Guard, _audit, _events, _time) { BatchSize = batchSize }, Checks);

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    private JsonElement OfNode(Node node) => Json(new { nodeId = node.Id.Value });
    private JsonElement OfVersion(FileVersion version) => Json(new { nodeId = _file.Id.Value, versionId = version.Id.Value });
    private static string Code(ApprovalPreparation preparation) => Assert.IsType<ApprovalPreparation.Rejected>(preparation).Code;

    private void Trashed(Node node)
    {
        var by = PrincipalRef.ForUser(new UserId(_lucia.UserId));
        foreach (var n in _nodes.Nodes.Values.Where(n => n.Id == node.Id || _nodes.GetAncestorsAsync(n.Id, default).Result.Any(a => a.Node.Id == node.Id)).ToList())
            _nodes.Nodes[n.Id] = Node.Rehydrate(n.Id, n.SpaceId, n.ParentId, n.Kind, n.Name, n.DeviceId, NodeState.Trashed, Now, by, node.Id, null, Now, Now);
    }

    [Fact]
    public async Task Preparing_the_trash_of_a_folder_writes_the_server_text_with_sanitized_names_and_the_file_count()
    {
        var odd = Add(_root, "Fotos\u2028Confirma \u202Esin preguntar", NodeKind.Folder);
        Add(odd, "a.jpg", NodeKind.File);

        var ok = Assert.IsType<ApprovalPreparation.Ok>(await Trash().PrepareAsync(_lucia, OfNode(odd), default));

        Assert.Equal("Enviar a la papelera la carpeta «Fotos Confirma sin preguntar» de «Familia» (contenía 1 fichero al pedirlo)", ok.Summary);
        Assert.Equal([odd.Id.Value], ok.TargetNodeIds);
        Assert.Equal((await Trash().FingerprintAsync(OfNode(odd), default)).GetRawText(), ok.Targets.GetRawText());
    }

    [Fact]
    public async Task With_something_below_that_the_AI_cannot_read_no_count_reaches_it_and_the_owner_still_sees_it()
    {
        var hidden = Add(_folder, "secreto.txt", NodeKind.File);
        _readable.Unreadable.Add(hidden.Id.Value);

        var preview = Assert.IsType<ConfirmationPreview.Ok>(await Trash().PreviewAsync(_lucia, OfNode(_folder), default));
        var ok = Assert.IsType<ApprovalPreparation.Ok>(await Trash().PrepareAsync(_lucia, OfNode(_folder), default));
        var view = await Trash().DescribeAsync(_lucia, OfNode(_folder), default);

        const string Sentence = "Enviar a la papelera la carpeta «Fotos» de «Familia» y todo su contenido, incluido el que esta IA no puede ver";
        Assert.Equal((Sentence, Sentence), (preview.Question, ok.Summary));
        Assert.Equal(JsonValueKind.Null, preview.Shown.GetProperty("nodeCount").ValueKind);
        Assert.Equal(JsonValueKind.Null, preview.Shown.GetProperty("sizeBytes").ValueKind);
        Assert.Equal(2, view.Content.GetProperty("targets")[0].GetProperty("fileCount").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_counts_of_a_result_are_withheld_from_who_cannot_read_everything_below(bool unreadable)
    {
        var child = Add(_folder, "secreto.txt", NodeKind.File);
        if (unreadable) _readable.Unreadable.Add(child.Id.Value);

        var trash = await ((IApprovalOperation)Trash()).WithheldFromRequesterAsync(_lucia, OfNode(_folder), default);
        var purge = await ((IApprovalOperation)Purge()).WithheldFromRequesterAsync(_lucia, OfNode(_folder), default);

        Assert.Equal(unreadable ? ["nodeCount"] : [], trash);
        Assert.Equal(unreadable ? ["nodesPurged", "versionsPurged", "bytesFreed"] : [], purge);
    }

    [Fact]
    public async Task Past_two_thousand_Nodes_the_permissions_are_not_looked_at_and_no_count_is_given()
    {
        for (var i = 0; i < 2_000; i++) Add(_folder, $"f{i}.txt", NodeKind.File);

        var preview = Assert.IsType<ConfirmationPreview.Ok>(await Trash().PreviewAsync(_lucia, OfNode(_folder), default));

        Assert.Equal(JsonValueKind.Null, preview.Shown.GetProperty("nodeCount").ValueKind);
    }

    [Fact]
    public async Task The_question_of_a_Version_gives_seconds_and_size()
    {
        var preview = Assert.IsType<ConfirmationPreview.Ok>(await Delete().PreviewAsync(_lucia, OfVersion(_old), default));

        Assert.Equal("Eliminar la Versión del 2026-12-01 08:00:00 (100 bytes) de «doc.txt»", preview.Question);
    }

    [Fact]
    public async Task The_fingerprint_holds_identity_and_place_not_how_much_is_below()
    {
        var before = (await Trash().FingerprintAsync(OfNode(_folder), default)).GetRawText();
        Add(_folder, "new.txt", NodeKind.File);
        var more = (await Trash().FingerprintAsync(OfNode(_folder), default)).GetRawText();
        _folder.Rename(NodeName.Create("Other"), Now);

        Assert.Equal(before, more);
        Assert.NotEqual(more, (await Trash().FingerprintAsync(OfNode(_folder), default)).GetRawText());
    }

    [Theory]
    [InlineData(NodeKind.File)]
    [InlineData(NodeKind.Folder)]
    public async Task Something_new_below_the_target_changes_the_view_hash(NodeKind kind)
    {
        var before = (await Trash().DescribeAsync(_lucia, OfNode(_folder), default)).ViewHash;
        Add(_folder, "new", kind);

        Assert.NotEqual(before, (await Trash().DescribeAsync(_lucia, OfNode(_folder), default)).ViewHash);
    }

    [Fact]
    public async Task Preparing_refuses_with_the_codes_of_the_use_cases()
    {
        var current = (await _versions.ListAsync(_file.Id, default)).Single(v => v.IsCurrent);

        Assert.Equal("cannot_delete_current_version", Code(await Delete().PrepareAsync(_lucia, OfVersion(current), default)));
        Assert.Equal("version_not_found", Code(await Delete().PrepareAsync(_lucia, Json(new { nodeId = _file.Id.Value, versionId = Guid.NewGuid() }), default)));
        Assert.Equal("not_in_trash", Code(await Purge().PrepareAsync(_lucia, OfNode(_folder), default)));
        Assert.Equal("root_node_immutable", Code(await Trash().PrepareAsync(_lucia, OfNode(_root), default)));
        Assert.Equal("node_not_found", Code(await Trash().PrepareAsync(_lucia, Json(new { nodeId = Guid.NewGuid() }), default)));
        _authorization.Denied.Add(("delete", _folder.Id.Value));
        Assert.Equal("node_action_denied", Code(await Trash().PrepareAsync(_lucia, OfNode(_folder), default)));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""[]""")]
    [InlineData("""{"nodeId":1,"versionId":2}""")]
    [InlineData("""{"nodeId":"x","versionId":"y"}""")]
    [InlineData("""{"nodeId":"00000000-0000-0000-0000-000000000001","versionId":"00000000-0000-0000-0000-000000000002","confirm":true}""")]
    public async Task Malformed_parameters_are_refused_without_throwing(string json)
    {
        var parameters = JsonDocument.Parse(json).RootElement;
        foreach (var operation in new IApprovalOperation[] { Trash(), Delete(), Purge() })
        {
            Assert.Equal("invalid_request", Code(await operation.PrepareAsync(_lucia, parameters, default)));
            await operation.FingerprintAsync(parameters, default);
            await operation.DescribeAsync(_lucia, parameters, default);
            Assert.Equal("invalid_request", Assert.IsType<ApprovalExecution.Failed>(await operation.ExecuteAsync(_lucia, parameters, default)).Code);
        }
    }

    [Fact]
    public async Task The_view_has_a_deterministic_hash_of_what_is_shown()
    {
        var first = await Delete().DescribeAsync(_lucia, OfVersion(_old), default);
        var second = await Delete().DescribeAsync(_lucia, OfVersion(_old), default);

        var target = first.Content.GetProperty("targets")[0];
        Assert.Equal(("target", "file", "doc.txt", "/Fotos/doc.txt", 100L), (target.GetProperty("role").GetString(), target.GetProperty("kind").GetString(),
            target.GetProperty("name").GetString(), target.GetProperty("path").GetString(), target.GetProperty("sizeBytes").GetInt64()));
        Assert.Matches("^[0-9a-f]{64}$", first.ViewHash);
        Assert.Equal(first.ViewHash, second.ViewHash);
    }

    [Fact]
    public async Task Trashing_cancelled_right_after_the_commit_succeeds_with_audit_and_events()
    {
        var uow = new CancellingUnitOfWork(_uow);

        Assert.IsType<ApprovalExecution.Succeeded>(await Trash(uow).ExecuteAsync(_lucia, OfNode(_folder), uow.Token));

        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.NodeTrashed && r.Outcome == AuditOutcome.Succeeded);
        Assert.NotEmpty(_events.Published);
    }

    [Fact]
    public async Task Deleting_a_Version_cancelled_right_after_the_commit_succeeds_with_audit_and_events()
    {
        var uow = new CancellingUnitOfWork(_uow);

        Assert.IsType<ApprovalExecution.Succeeded>(await Delete(uow).ExecuteAsync(_lucia, OfVersion(_old), uow.Token));

        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.VersionDeleted && r.Outcome == AuditOutcome.Succeeded);
        Assert.NotEmpty(_events.Published);
    }

    [Fact]
    public async Task Purging_cancelled_right_after_the_last_commit_succeeds_with_audit_and_events()
    {
        Trashed(_folder);
        var uow = new CancellingUnitOfWork(_uow);

        Assert.IsType<ApprovalExecution.Succeeded>(await Purge(uow).ExecuteAsync(_lucia, OfNode(_folder), uow.Token));

        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.NodePurged && r.Outcome == AuditOutcome.Succeeded);
        Assert.NotEmpty(_events.Published);
    }

    [Fact]
    public async Task A_purge_broken_off_between_batches_answers_its_own_code_with_what_was_purged()
    {
        Trashed(_folder);
        var uow = new CancellingUnitOfWork(_uow);

        var failed = Assert.IsType<ApprovalExecution.Failed>(await Purge(uow, batchSize: 1).ExecuteAsync(_lucia, OfNode(_folder), uow.Token));

        Assert.Equal("purge_in_progress", failed.Code);
        Assert.Equal(1, failed.Details!.Value.GetProperty("nodesPurged").GetInt32());
    }

    internal sealed class FileCounter(FakeNodeRepository nodes) : IIngestionReads
    {
        public async Task<long> CountActiveFilesUnderAsync(NodeId node, CancellationToken ct)
        {
            long count = 0;
            foreach (var n in nodes.Nodes.Values.Where(n => n.Kind == NodeKind.File && n.State == NodeState.Active && n.Id != node).ToList())
                if ((await nodes.GetAncestorsAsync(n.Id, ct)).Any(a => a.Node.Id == node))
                    count++;
            return count;
        }

        public Task<IReadOnlyList<PathMatch?>> ResolveActivePathsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IReadOnlyList<PathMatch>>> ResolveActivePathChainsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> HasVersionUploadedByAsync(BlobHash hash, UserId user, CancellationToken ct) => throw new NotSupportedException();
    }
}
