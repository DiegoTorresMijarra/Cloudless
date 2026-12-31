using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Confirmations;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using System.Text.Json;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0302 (storage.md 14.1, mcp.md 5.5 and 5.6): the approvable operation storage.move_node.</summary>
public class MoveNodeApprovalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly NoVersions _versions = new();
    private readonly ScriptedAuthorization _authorization = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly ScriptedReaders _readers = new();
    private readonly Space _space;
    private readonly Node _root;
    private readonly Node _source;
    private readonly Node _shared;
    private readonly CurrentPrincipal _lucia = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    public MoveNodeApprovalTests()
    {
        (_space, _root) = AddSpace("Familia");
        _source = Add(_root, "Fotos");
        _shared = Add(_root, "Compartido");
    }

    private (Space, Node) AddSpace(string name)
    {
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), SpaceKind.Shared, new UserId(_lucia.UserId), null, null, 30, Now);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        return (space, root);
    }

    private Node Add(Node parent, string name)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create(name), parent, ancestors, 128, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private sealed class ScriptedReaders : IAuthorizationQueries
    {
        public List<NewReader> Readers { get; } = [];
        public bool Truncated { get; set; }
        public Exception? Fails { get; set; }

        public Task<NewReadersResult> GetNewReadersAsync(Guid nodeId, Guid destParentId, int maxCandidates, CancellationToken ct) =>
            Fails is null ? Task.FromResult(new NewReadersResult(Readers.ToList(), Truncated)) : Task.FromException<NewReadersResult>(Fails);

        public Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(CurrentPrincipal principal, string action,
            IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();

        public void Add(int count)
        {
            for (var i = 0; i < count; i++)
                Readers.Add(new NewReader(Guid.NewGuid(), $"zz-reader{Readers.Count:00}", $"Nombre Secreto {Readers.Count:00}"));
        }
    }

    private MoveNodeApproval Sut()
    {
        var time = new FakeTimeProvider(Now);
        var guard = new NodeAccessGuard(_authorization, _audit, time);
        var reads = new StorageApprovalOperationsTests.FileCounter(_nodes);
        var moves = new NodeMoves(_nodes, _spaces, _versions, _versions, new FakeUsageCounters(), new FakeUnitOfWork(), new FixedStorageSettings(),
            guard, _audit, _events, time);
        return new MoveNodeApproval(new DescribeApprovalTargets(_nodes, _spaces, new FakeVersions(), reads, guard, FakeReadQueries.AllowAll), moves, _nodes, _readers,
            new SharingDeltaSettings());
    }

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    private JsonElement Move(Node? destination = null) => Json(new { nodeId = _source.Id.Value, newParentId = (destination ?? _shared).Id.Value });
    private static string Code(ApprovalPreparation preparation) => Assert.IsType<ApprovalPreparation.Rejected>(preparation).Code;
    private static string[] Warnings(ApprovalView view) => view.Content.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();

    [Fact]
    public async Task The_AI_learns_how_many_would_gain_access_but_never_who()
    {
        _readers.Add(2);

        var prepared = Assert.IsType<ApprovalPreparation.Ok>(await Sut().PrepareAsync(_lucia, Move(), default));

        Assert.Equal("Mover «Fotos» a «Compartido»; al pedirlo, lo iban a ver 2 personas más", prepared.Summary);
        var seenByTheAi = JsonSerializer.Serialize(prepared);
        Assert.DoesNotContain("zz-reader", seenByTheAi);
        Assert.DoesNotContain("Secreto", seenByTheAi);
    }

    [Fact]
    public async Task The_new_name_of_the_AI_goes_only_in_aiText_and_moving_and_renaming_is_one_operation_whose_result_names_nobody()
    {
        _readers.Add(1);
        var parameters = Json(new { nodeId = _source.Id.Value, newParentId = _shared.Id.Value, newName = "Texto de la IA" });

        var prepared = Assert.IsType<ApprovalPreparation.Ok>(await Sut().PrepareAsync(_lucia, parameters, default));
        var done = Assert.IsType<ApprovalExecution.Succeeded>(await Sut().ExecuteAsync(_lucia, parameters, default));

        Assert.DoesNotContain("Texto de la IA", prepared.Summary);
        Assert.Contains("con el nombre indicado por la IA", prepared.Summary);
        Assert.Equal("""[{"label":"Nombre nuevo","value":"Texto de la IA"}]""", prepared.AiText!.ToJson().GetRawText());
        Assert.Equal(_shared.Id, _nodes.Nodes[_source.Id].ParentId);
        Assert.Equal("Texto de la IA", _nodes.Nodes[_source.Id].Name.Value);
        Assert.DoesNotContain("zz-reader", done.Public.ToString());
    }

    [Fact]
    public async Task The_question_says_where_it_goes_and_the_new_name_of_the_AI_quoted()
    {
        _readers.Add(1);
        var parameters = Json(new { nodeId = _source.Id.Value, newParentId = _shared.Id.Value, newName = "Texto de la IA" });

        var preview = Assert.IsType<ConfirmationPreview.Ok>(await Sut().PreviewAsync(_lucia, parameters, default));

        Assert.Equal("1 persona más podrá ver «Fotos». Se moverá a «Compartido» y se renombrará con el nombre indicado por la IA" +
            "\nNombre indicado por la IA: «Texto de la IA»", preview.Question);
    }

    [Fact]
    public async Task The_targets_of_the_request_of_a_move_include_the_destination()
    {
        var prepared = Assert.IsType<ApprovalPreparation.Ok>(await Sut().PrepareAsync(_lucia, Move(), default));

        Assert.Equal([_source.Id.Value, _shared.Id.Value], prepared.TargetNodeIds);
    }

    [Fact]
    public async Task One_new_reader_is_written_in_the_singular()
    {
        _readers.Add(1);

        var prepared = Assert.IsType<ApprovalPreparation.Ok>(await Sut().PrepareAsync(_lucia, Move(), default));

        Assert.EndsWith("; al pedirlo, lo iba a ver 1 persona más", prepared.Summary);
    }

    [Fact]
    public async Task The_view_lists_at_most_20_new_readers_and_says_how_many_more_and_that_the_list_may_be_incomplete()
    {
        _readers.Add(23);
        _readers.Truncated = true;

        var view = await Sut().DescribeAsync(_lucia, Move(), default);

        var listed = view.Content.GetProperty("newReaders").EnumerateArray().ToList();
        Assert.Equal(20, listed.Count);
        Assert.Equal("zz-reader00", listed[0].GetProperty("userName").GetString());
        Assert.Equal(["source", "destination"], view.Content.GetProperty("targets").EnumerateArray().Select(t => t.GetProperty("role").GetString()));
        Assert.Equal(["Lo podrán ver personas que hoy no lo ven (y 3 más).", "La lista de personas puede estar incompleta."], Warnings(view));
    }

    [Theory]
    [InlineData("busy")]
    [InlineData("timeout")]
    [InlineData("cancelled")]
    [InlineData("truncated")]
    public async Task When_the_new_readers_cannot_be_known_the_warning_is_shown(string cause)
    {
        _readers.Truncated = cause == "truncated";
        _readers.Fails = cause switch
        {
            "busy" => new AuthorizationBusyException("busy"),
            "timeout" => new TimeoutException(),
            "cancelled" => new OperationCanceledException(),
            _ => null,
        };

        var prepared = Assert.IsType<ApprovalPreparation.Ok>(await Sut().PrepareAsync(_lucia, Move(), default));
        var view = await Sut().DescribeAsync(_lucia, Move(), default);

        Assert.EndsWith("puede que lo vea más gente", prepared.Summary);
        Assert.Contains("La lista de personas puede estar incompleta.", Warnings(view));
    }

    [Fact]
    public async Task A_change_of_the_readers_changes_the_view_hash_but_not_the_fingerprint()
    {
        _readers.Add(21);
        var view = await Sut().DescribeAsync(_lucia, Move(), default);
        var fingerprint = (await Sut().FingerprintAsync(Move(), default)).GetRawText();
        _readers.Readers[20] = new NewReader(Guid.NewGuid(), "zz-other", "Otra"); // beyond the 20 that are listed

        Assert.NotEqual(view.ViewHash, (await Sut().DescribeAsync(_lucia, Move(), default)).ViewHash);
        Assert.Equal(fingerprint, (await Sut().FingerprintAsync(Move(), default)).GetRawText());
    }

    [Fact]
    public async Task The_fingerprint_changes_when_the_destination_is_renamed()
    {
        var before = (await Sut().FingerprintAsync(Move(), default)).GetRawText();
        _shared.Rename(NodeName.Create("Público"), Now);

        Assert.NotEqual(before, (await Sut().FingerprintAsync(Move(), default)).GetRawText());
    }

    [Fact]
    public async Task Prepare_authorizes_as_the_use_case_and_changes_nothing()
    {
        var (_, other) = AddSpace("Otro");

        Assert.Equal("invalid_request", Code(await Sut().PrepareAsync(_lucia, Json(new { nodeId = _source.Id.Value }), default)));
        Assert.Equal("invalid_request", Code(await Sut().PrepareAsync(_lucia, Json(new { nodeId = _source.Id.Value, newParentId = _shared.Id.Value, confirm = true }), default)));
        Assert.Equal("cross_space_move_not_allowed", Code(await Sut().PrepareAsync(_lucia, Move(other), default)));
        _authorization.Denied.Add(("write", _shared.Id.Value));
        Assert.Equal("node_action_denied", Code(await Sut().PrepareAsync(_lucia, Move(), default)));
        _authorization.Denied.Add(("read", _shared.Id.Value));
        Assert.Equal("node_not_found", Code(await Sut().PrepareAsync(_lucia, Move(), default)));
        Assert.Equal("cross_space_move_not_allowed", Assert.IsType<ApprovalExecution.Failed>(await Sut().ExecuteAsync(_lucia, Move(other), default)).Code);
        _authorization.Denied.Clear();
        Assert.IsType<ApprovalPreparation.Ok>(await Sut().PrepareAsync(_lucia, Move(), default));
        Assert.Equal(_root.Id, _nodes.Nodes[_source.Id].ParentId);
        Assert.Contains(("move", _source.Id.Value), _authorization.Checked);
        Assert.Contains(("write", _shared.Id.Value), _authorization.Checked);
    }

    private async Task<ApprovalExecution> ApproveThenExecuteAsync(Action between)
    {
        IApprovalOperation sut = Sut();
        var view = await sut.DescribeAsync(_lucia, Move(), default);
        between();
        return await sut.ExecuteShownAsync(_lucia, Move(), view.Shown, default);
    }

    [Theory]
    [InlineData("readers")]
    [InlineData("readers-unknown")]
    [InlineData("versions")]
    public async Task What_grew_since_it_was_shown_moves_nothing(string grown)
    {
        _readers.Add(1);
        _versions.Nearest = node => node == _shared.Id ? VersioningPolicy.Create(true, 3, null) : null;
        _versions.Candidates = 1;

        var done = await ApproveThenExecuteAsync(() =>
        {
            if (grown == "readers")
                _readers.Add(1);
            else if (grown == "readers-unknown")
                _readers.Truncated = true;
            else
                _versions.Candidates = 2;
        });

        Assert.Equal("approval_target_changed", Assert.IsType<ApprovalExecution.Failed>(done).Code);
        Assert.Equal(_root.Id, _nodes.Nodes[_source.Id].ParentId);
    }

    [Fact]
    public async Task With_fewer_readers_and_fewer_Versions_lost_than_shown_it_moves()
    {
        _readers.Add(2);
        _versions.Nearest = node => node == _shared.Id ? VersioningPolicy.Create(true, 3, null) : null;
        _versions.Candidates = 2;

        var done = await ApproveThenExecuteAsync(() =>
        {
            _readers.Readers.RemoveAt(0);
            _versions.Candidates = 1;
        });

        Assert.IsType<ApprovalExecution.Succeeded>(done);
        Assert.Equal(_shared.Id, _nodes.Nodes[_source.Id].ParentId);
    }

    [Fact]
    public async Task Cancelling_right_after_the_commit_still_succeeds_with_audit_and_events()
    {
        using var cancel = new CancellationTokenSource();
        _events.Published.Clear();
        var audit = new CancellingAudit(_audit, cancel);
        var time = new FakeTimeProvider(Now);
        var guard = new NodeAccessGuard(_authorization, _audit, time);
        var reads = new StorageApprovalOperationsTests.FileCounter(_nodes);
        var moves = new NodeMoves(_nodes, _spaces, _versions, _versions, new FakeUsageCounters(), new FakeUnitOfWork(), new FixedStorageSettings(),
            guard, audit, _events, time);
        var sut = new MoveNodeApproval(new DescribeApprovalTargets(_nodes, _spaces, new FakeVersions(), reads, guard, FakeReadQueries.AllowAll), moves, _nodes, _readers, new SharingDeltaSettings());

        var done = await sut.ExecuteAsync(_lucia, Move(), cancel.Token);

        Assert.IsType<ApprovalExecution.Succeeded>(done);
        Assert.True(cancel.IsCancellationRequested);
        Assert.Single(_audit.Records);
        Assert.Single(_events.Published);
    }

    /// <summary>Cancels the caller's token at the first record written after the commit.</summary>
    private sealed class CancellingAudit(FakeAuditLog inner, CancellationTokenSource cancel) : IAuditLog
    {
        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            cancel.Cancel();
            ct.ThrowIfCancellationRequested();
            return inner.RecordAsync(record, ct);
        }
    }
}
