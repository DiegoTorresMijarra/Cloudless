using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0285 (part of Storage): <c>WriteInlineFile</c>, <c>PreviewRestoreVersion</c> and their approvable operations, with fakes.</summary>
public class WriteInlineFileTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeBlobIndex _blobs = new();
    private readonly FakeBlobStore _store = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeUserQuotas _userQuotas = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Node _root;
    private readonly Node _docs;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly HashSet<(string, Guid)> _denied = [];

    public WriteInlineFileTests()
    {
        _uow.Counters = _counters;
        _versions.SelfAndAncestors = node =>
        {
            var chain = new List<NodeId>();
            for (NodeId? n = node; n is { } id && _nodes.Nodes.ContainsKey(id); n = _nodes.Nodes[id].ParentId)
                chain.Add(id);
            return chain;
        };
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Familia"), SpaceKind.Shared, new UserId(_userId), null, null, 30, Now);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        _nodes.Nodes[root.Id] = root;
        _root = root;
        _docs = Add(root, "Docs", NodeKind.Folder);
    }

    private CurrentPrincipal Ai => new(PrincipalType.Token, Guid.NewGuid(), _userId, GlobalRole.User, null, null, null);
    private CurrentPrincipal Person => new(PrincipalType.User, Guid.NewGuid(), _userId, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private Node Add(Node parent, string name, NodeKind kind)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 20, kind == NodeKind.DeviceRoot ? new DeviceId(Guid.NewGuid()) : null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
    private static BlobHash HashOf(string text) => new(Convert.ToHexStringLower(SHA256.HashData(Bytes(text))));

    private FileVersion Version(Node file, string text, int hoursAgo, bool current)
    {
        var at = Now.AddHours(-hoursAgo);
        var version = new FileVersion(FileVersionId.New(), file.Id, HashOf(text), Bytes(text).Length, at, at, PrincipalRef.ForUser(new UserId(_userId)), null, current, current ? null : at);
        _blobs.Rows[version.BlobHash] = new BlobRecord(version.BlobHash, version.Size, Now, Now, 1, BlobState.Present, null, null);
        _store.Objects[version.BlobHash] = Bytes(text);
        _versions.AddAsync(version, default).Wait();
        return version;
    }

    /// <summary>"notas.txt" with a current Version and <paramref name="old"/> previous ones.</summary>
    private Node Notes(int old)
    {
        var file = Add(_docs, "notas.txt", NodeKind.File);
        for (var i = old; i >= 1; i--)
            Version(file, "old" + i, i + 1, current: false);
        Version(file, "current", 1, current: true);
        return file;
    }

    private void Policy(bool enabled, int? maxVersions = null) =>
        _versions.Overrides[_docs.Id] = VersioningPolicy.Create(enabled, maxVersions, null);

    private NodeAccessGuard Guard => new(new DecidingAuthorization((action, node) =>
        _denied.Contains((action, node)) ? new AuthorizationDecision.Denied(default(DenialReason)) : new AuthorizationDecision.Allowed(false)), _audit, _time);

    private StorageIngestion Ingestion(IStorageUnitOfWork? uow = null)
    {
        var guard = Guard;
        var settings = new FixedStorageSettings();
        var work = uow ?? _uow;
        var useCases = new NodeUseCases(_nodes, _spaces, _versions, _versions, work, settings, guard, FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        var trash = new NodeTrash(_nodes, _spaces, work, settings, guard, new DecidingAuthorization((_, _) => new AuthorizationDecision.Allowed(false)),
            FakeReadQueries.AllowAll, new FakeCursorProtector(), _audit, _events, _time);
        return new StorageIngestion(_nodes, useCases, trash, guard, _spaces, _versions, _versions, _blobs, _store, _counters, _userQuotas,
            new FakeQuotaReservations(), work, settings, _audit, _events, new FakeIngestionReads(_nodes, _versions), _time);
    }

    private VersionManagement Management(IStorageUnitOfWork? uow = null) => new(_nodes, _spaces, _versions, _versions, _blobs, _counters, _userQuotas,
        uow ?? _uow, Guard, _audit, _events, _time);

    private DescribeApprovalTargets Describe => new(_nodes, _spaces, _versions, new StorageApprovalOperationsTests.FileCounter(_nodes), Guard, FakeReadQueries.AllowAll);

    private WriteInlineFile Write => new(Ingestion());
    private WriteInlineFileApproval WriteOp(IStorageUnitOfWork? uow = null) => new(Ingestion(uow), Describe, _store, new FixedStorageSettings());
    private RestoreVersionApproval RestoreOp(IStorageUnitOfWork? uow = null) => new(Describe, Management(uow));

    private Task<InlineWriteResult> Run(string name, string text, NamePolicy policy = NamePolicy.FailIfExists, bool confirm = false, CurrentPrincipal? by = null, Node? parent = null) =>
        Write.WriteAsync(by ?? Ai, new((parent ?? _docs).Id.Value, name, policy), Bytes(text), confirm, null, default);

    private async Task<string> Fails(Func<Task> act) => (await Assert.ThrowsAsync<NodeException>(act)).Code;

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private async Task<JsonElement> Staged(string name, string text, string onConflict, Node? parent = null)
    {
        var stored = await Write.StoreAsync(Ai, new((parent ?? _docs).Id.Value, name, NamePolicy.AddVersion), Bytes(text), null, default);
        return Json(new { parentId = (parent ?? _docs).Id.Value, name, onConflict, sha256 = stored.Sha256, size = stored.Size });
    }

    private JsonElement OfVersion(Node file, FileVersion version) => Json(new { nodeId = file.Id.Value, versionId = version.Id.Value });
    private async Task<FileVersion> Oldest(Node file) => (await _versions.ListAsync(file.Id, default)).OrderBy(v => v.SourceMTime).First();

    [Fact]
    public async Task Writing_a_new_text_file_creates_it_authored_by_the_token_and_audits_it()
    {
        var by = Ai;

        var written = Assert.IsType<InlineWriteResult.Written>(await Run("resumen.md", "hola", by: by));

        Assert.Equal(("resumen.md", true, false), (written.FinalName, written.IsCurrent, written.ReplacedWithoutVersioning));
        var version = Assert.Single(await _versions.ListAsync(new NodeId(written.NodeId), default));
        Assert.Equal((HashOf("hola"), DeviceCloud.Storage.Domain.PrincipalType.Token, by.PrincipalId), (version.BlobHash, version.UploadedBy.Type, version.UploadedBy.Id));
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.VersionCreated && r.Outcome == AuditOutcome.Succeeded);
    }

    [Fact]
    public async Task Each_name_policy_treats_a_taken_name()
    {
        var file = Notes(old: 0);

        Assert.Equal("name_conflict", await Fails(() => Run("notas.txt", "x")));
        var suffixed = Assert.IsType<InlineWriteResult.Written>(await Run("notas.txt", "x", NamePolicy.CreateWithSuffix));
        Assert.Equal("notas (1).txt", suffixed.FinalName);
        var added = Assert.IsType<InlineWriteResult.Written>(await Run("notas.txt", "y", NamePolicy.AddVersion));
        Assert.Equal((file.Id.Value, true, false), (added.NodeId, added.IsCurrent, added.ReplacedWithoutVersioning));
    }

    [Fact]
    public async Task A_deny_on_the_file_refuses_a_new_version()
    {
        var file = Notes(old: 0);
        _denied.Add((NodeActions.Write, file.Id.Value));

        Assert.Equal("node_action_denied", await Fails(() => Run("notas.txt", "x", NamePolicy.AddVersion)));
    }

    [Theory]
    [InlineData(true, 3, 3)]
    [InlineData(false, 0, 0)]
    public async Task Losing_a_Version_asks_for_confirmation_and_stores_nothing(bool enabled, int maxVersions, int old)
    {
        var file = Notes(old);
        Policy(enabled, enabled ? maxVersions : null);

        var asked = Assert.IsType<InlineWriteResult.ConfirmationRequired>(await Run("notas.txt", "nuevo", NamePolicy.AddVersion));

        Assert.Equal(1, asked.AffectedVersions);
        Assert.Equal(0, _store.Puts);
        Assert.Equal(old + 1, (await _versions.ListAsync(file.Id, default)).Count);
        var written = Assert.IsType<InlineWriteResult.Written>(await Run("notas.txt", "nuevo", NamePolicy.AddVersion, confirm: true));
        Assert.Equal(!enabled, written.ReplacedWithoutVersioning);
    }

    [Fact]
    public async Task A_loss_that_appears_between_the_check_and_the_lock_asks_for_confirmation()
    {
        var file = Notes(old: 0);
        var uow = new HookedUnitOfWork(_uow, () => Policy(enabled: false));

        var result = await new WriteInlineFile(Ingestion(uow)).WriteAsync(Ai, new(_docs.Id.Value, "notas.txt", NamePolicy.AddVersion), Bytes("z"), false, null, default);

        Assert.Equal(1, Assert.IsType<InlineWriteResult.ConfirmationRequired>(result).AffectedVersions);
        Assert.Single(await _versions.ListAsync(file.Id, default));
    }

    [Fact]
    public async Task An_AI_credential_never_writes_under_a_DeviceRoot_and_nothing_is_stored()
    {
        var phone = Add(_root, "Movil", NodeKind.DeviceRoot);
        var inside = Add(phone, "DCIM", NodeKind.Folder);

        Assert.Equal("device_root_read_only_for_ai", await Fails(() => Run("a.txt", "x", parent: inside)));
        Assert.Equal("device_root_read_only_for_ai", await Fails(() => Run("a.txt", "x", parent: phone)));
        Assert.Equal(0, _store.Puts);
        Assert.IsType<InlineWriteResult.Written>(await Run("a.txt", "x", by: Person, parent: inside));
    }

    [Fact]
    public async Task Quota_size_and_trash_are_refused()
    {
        Assert.Equal("content_too_large", await Fails(() => Write.WriteAsync(Ai, new(_docs.Id.Value, "a", NamePolicy.FailIfExists), Bytes("123"), false, null, default, 2)));
        Assert.Equal(0, _store.Puts);
        _userQuotas.Quotas[new UserId(_userId)] = new UserQuota(new UserId(_userId), 2);
        var error = await Assert.ThrowsAsync<NodeException>(() => Run("a.txt", "12345"));
        Assert.Equal(("quota_exceeded", "user"), (error.Code, (string)error.Extensions!["scope"]!));
        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.VersionCreated);
    }

    [Fact]
    public async Task Restoring_previews_the_loss_of_the_retention()
    {
        var file = Notes(old: 3);
        Policy(enabled: true, maxVersions: 3);
        var source = await Oldest(file);

        Assert.Equal(1, await Management().PreviewRestoreAsync(Ai, file.Id.Value, source.Id.Value, null, default));
        Policy(enabled: true, maxVersions: 10);
        Assert.Equal(0, await Management().PreviewRestoreAsync(Ai, file.Id.Value, source.Id.Value, null, default));
    }

    [Fact]
    public async Task The_write_operation_shows_size_hash_and_a_sanitized_fragment_and_keeps_the_new_name_in_aiText()
    {
        var parameters = await Staged("Aprueba\u202Eya.txt", "línea\u202E uno" + new string('a', 600), "fail");

        var ok = Assert.IsType<ApprovalPreparation.Ok>(await WriteOp().PrepareAsync(Ai, parameters, default));
        var view = (await WriteOp().DescribeAsync(Person, parameters, default)).Content;

        Assert.Equal("Crear un fichero en la carpeta «Docs» de «Familia» con el nombre indicado por la IA", ok.Summary);
        Assert.Equal("""[{"label":"Nombre del fichero","value":"Apruebaya.txt"}]""", ok.AiText!.ToJson().GetRawText());
        var content = view.GetProperty("content");
        Assert.Equal(parameters.GetProperty("sha256").GetString(), content.GetProperty("sha256").GetString());
        Assert.StartsWith("línea uno", content.GetProperty("preview").GetString());
        Assert.Equal(500, content.GetProperty("preview").GetString()!.Length);
        Assert.True(content.GetProperty("previewTruncated").GetBoolean());
    }

    [Fact]
    public async Task The_write_operation_warns_of_the_loss_and_runs_as_the_approver()
    {
        var file = Notes(old: 0);
        Policy(enabled: false);
        var parameters = await Staged("notas.txt", "nuevo", "new_version");
        var approver = Person;

        var ok = Assert.IsType<ApprovalPreparation.Ok>(await WriteOp().PrepareAsync(Ai, parameters, default));
        var view = (await WriteOp().DescribeAsync(approver, parameters, default)).Content;
        Assert.IsType<ApprovalExecution.Succeeded>(await WriteOp().ExecuteAsync(approver, parameters, default));

        Assert.Equal("Sustituir el contenido de «notas.txt»: la carpeta no guarda Versiones y el contenido actual se perderá", ok.Summary);
        Assert.Equal("La carpeta no guarda Versiones: se perderá el contenido actual de «notas.txt»", Assert.Single(view.GetProperty("warnings").EnumerateArray()).GetString());
        Assert.Equal(approver.PrincipalId, Assert.Single(await _versions.ListAsync(file.Id, default)).UploadedBy.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_versioning_write_and_restore_say_that_the_current_content_is_lost(bool restore)
    {
        var file = Notes(old: 1);
        Policy(enabled: false);
        IApprovalOperation operation = restore ? RestoreOp() : WriteOp();
        var parameters = restore
            ? Json(new { nodeId = file.Id.Value, versionId = (await Oldest(file)).Id.Value })
            : await Staged("notas.txt", "nuevo", "new_version");

        var ok = Assert.IsType<ApprovalPreparation.Ok>(await operation.PrepareAsync(Ai, parameters, default));
        var warnings = (await operation.DescribeAsync(Person, parameters, default)).Content.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();

        Assert.Contains("la carpeta no guarda Versiones y el contenido actual se perderá", ok.Summary);
        Assert.Equal("La carpeta no guarda Versiones: se perderá el contenido actual de «notas.txt»", warnings[0]);
    }

    [Fact]
    public void The_write_operation_declares_its_own_pending_limit()
    {
        IApprovalOperation operation = WriteOp();

        Assert.Equal((2, "write_too_many_pending"), (operation.MaxPendingPerCredential, operation.TooManyPendingCode));
    }

    [Fact]
    public async Task The_write_operation_refuses_a_missing_Blob_a_DeviceRoot_and_malformed_parameters()
    {
        var parameters = await Staged("a.txt", "x", "fail");
        var gone = Json(new { parentId = _docs.Id.Value, name = "a.txt", onConflict = "fail", sha256 = HashOf("never").Value, size = 5 });

        Assert.Equal("blob_unavailable", Assert.IsType<ApprovalPreparation.Rejected>(await WriteOp().PrepareAsync(Ai, gone, default)).Code);
        Assert.Equal("blob_unavailable", Assert.IsType<ApprovalExecution.Failed>(await WriteOp().ExecuteAsync(Person, gone, default)).Code);
        Assert.Equal("invalid_request", Assert.IsType<ApprovalPreparation.Rejected>(await WriteOp().PrepareAsync(Ai, Json(new { parentId = _docs.Id.Value }), default)).Code);
        // The folder becomes a DeviceRoot's between the request and the approval: the approver is a person, the write is still the AI's.
        var phone = Add(_root, "Movil", NodeKind.DeviceRoot);
        _nodes.Nodes[_docs.Id] = Node.Rehydrate(_docs.Id, _docs.SpaceId, phone.Id, _docs.Kind, _docs.Name, null, NodeState.Active, null, null, null, null, Now, Now);
        Assert.Equal("device_root_read_only_for_ai", Assert.IsType<ApprovalExecution.Failed>(await WriteOp().ExecuteAsync(Person, parameters, default)).Code);
        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.VersionCreated);
    }

    [Fact]
    public async Task A_change_of_what_would_be_lost_between_the_read_and_the_lock_is_a_target_change()
    {
        var file = Notes(old: 0);
        var parameters = await Staged("notas.txt", "nuevo", "new_version");
        var before = (await WriteOp().FingerprintAsync(parameters, default)).GetRawText();
        var uow = new HookedUnitOfWork(_uow, () => Policy(enabled: false));

        var result = await WriteOp(uow).ExecuteAsync(Person, parameters, default);

        Assert.Equal("approval_target_changed", Assert.IsType<ApprovalExecution.Failed>(result).Code);
        Assert.Single(await _versions.ListAsync(file.Id, default));
        Assert.NotEqual(before, (await WriteOp().FingerprintAsync(parameters, default)).GetRawText());
    }

    [Fact]
    public async Task The_restore_operation_shows_the_loss_and_restores()
    {
        var file = Notes(old: 3);
        Policy(enabled: true, maxVersions: 3);
        var parameters = OfVersion(file, await Oldest(file));

        var ok = Assert.IsType<ApprovalPreparation.Ok>(await RestoreOp().PrepareAsync(Ai, parameters, default));
        var view = (await RestoreOp().DescribeAsync(Person, parameters, default)).Content;
        Assert.IsType<ApprovalExecution.Succeeded>(await RestoreOp().ExecuteAsync(Person, parameters, default));

        Assert.Equal("Restaurar una Versión anterior de «notas.txt» de «Familia»: al pedirlo se iba a perder 1 Versión anterior", ok.Summary);
        Assert.Contains("Se perderá 1 Versión anterior de «notas.txt»", view.GetProperty("warnings")[0].GetString());
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.VersionRestored && r.Outcome == AuditOutcome.Succeeded);
    }

    [Fact]
    public async Task The_restore_operation_refuses_a_DeviceRoot_at_request_and_at_execution_but_a_person_still_restores()
    {
        var file = Notes(old: 1);
        var parameters = OfVersion(file, await Oldest(file));
        MoveDocsUnderADeviceRoot();

        Assert.Equal("device_root_read_only_for_ai", Assert.IsType<ApprovalPreparation.Rejected>(await RestoreOp().PrepareAsync(Ai, parameters, default)).Code);
        Assert.Equal("device_root_read_only_for_ai", Assert.IsType<ApprovalExecution.Failed>(await RestoreOp().ExecuteAsync(Person, parameters, default)).Code);
        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.VersionRestored);

        await Management().RestoreAsync(Person, file.Id.Value, (await Oldest(file)).Id.Value, null, default);
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.VersionRestored && r.Outcome == AuditOutcome.Succeeded);
    }

    [Fact]
    public async Task A_DeviceRoot_that_appears_between_the_check_and_the_lock_stops_the_restore()
    {
        var file = Notes(old: 1);
        var parameters = OfVersion(file, await Oldest(file));

        var result = await RestoreOp(new HookedUnitOfWork(_uow, MoveDocsUnderADeviceRoot)).ExecuteAsync(Person, parameters, default);

        Assert.Equal("device_root_read_only_for_ai", Assert.IsType<ApprovalExecution.Failed>(result).Code);
        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.VersionRestored);
    }

    private void MoveDocsUnderADeviceRoot()
    {
        var phone = Add(_root, "Movil", NodeKind.DeviceRoot);
        _nodes.Nodes[_docs.Id] = Node.Rehydrate(_docs.Id, _docs.SpaceId, phone.Id, _docs.Kind, _docs.Name, null, NodeState.Active, null, null, null, null, Now, Now);
    }

    [Fact]
    public async Task Writing_cancelled_right_after_the_commit_succeeds_with_audit_and_events()
    {
        var parameters = await Staged("a.txt", "x", "fail");
        var uow = new CancellingUnitOfWork(_uow);

        Assert.IsType<ApprovalExecution.Succeeded>(await WriteOp(uow).ExecuteAsync(Person, parameters, uow.Token));

        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.VersionCreated && r.Outcome == AuditOutcome.Succeeded);
        Assert.NotEmpty(_events.Published);
    }

    [Fact]
    public async Task Restoring_cancelled_right_after_the_commit_succeeds_with_audit_and_events()
    {
        var file = Notes(old: 1);
        var parameters = OfVersion(file, await Oldest(file));
        var uow = new CancellingUnitOfWork(_uow);

        Assert.IsType<ApprovalExecution.Succeeded>(await RestoreOp(uow).ExecuteAsync(Person, parameters, uow.Token));

        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.VersionRestored && r.Outcome == AuditOutcome.Succeeded);
        Assert.NotEmpty(_events.Published);
    }

    /// <summary>Changes something right before the transaction starts: what a concurrent writer would do between the check and the lock.</summary>
    private static JsonElement Preview(ConfirmationPreview preview, out string question)
    {
        var ok = Assert.IsType<ConfirmationPreview.Ok>(preview);
        question = ok.Question;
        return ok.Shown;
    }

    [Theory]
    [InlineData(true, 3, 3, "Se perderá 1 Versión anterior de «notas.txt»", 1, false)]
    [InlineData(false, null, 0, "Sustituir el contenido de «notas.txt»: la carpeta no guarda Versiones y el contenido actual se perderá", 1, true)]
    [InlineData(false, null, 1, "Sustituir el contenido de «notas.txt»: la carpeta no guarda Versiones y el contenido actual se perderá", 1, true)]
    [InlineData(true, null, 0, "Guardar una Versión nueva de «notas.txt»", 0, false)]
    public async Task The_write_question_says_what_is_lost_without_needing_the_Blob(bool enabled, int? maxVersions, int old, string expected, int lost, bool replaces)
    {
        Notes(old);
        Policy(enabled, maxVersions);
        var parameters = Json(new { parentId = _docs.Id.Value, name = "notas.txt", onConflict = "new_version", sha256 = HashOf("nuevo").Value, size = 5 });

        var shown = Preview(await ((IConfirmableOperation)WriteOp()).PreviewAsync(Ai, parameters, default), out var question);

        Assert.Equal(expected, question);
        Assert.Equal((expected, lost, replaces), (shown.GetProperty("question").GetString(),
            shown.GetProperty("affectedVersions").GetInt32(), shown.GetProperty("replaces").GetBoolean()));
    }

    [Theory]
    [InlineData(true, 3, "Restaurar una Versión anterior de «notas.txt» de «Familia»: se perderá 1 Versión anterior", 1)]
    [InlineData(false, null, "Restaurar una Versión anterior de «notas.txt» de «Familia»: la carpeta no guarda Versiones y el contenido actual se perderá", 1)]
    public async Task The_restore_question_says_what_is_lost(bool enabled, int? maxVersions, string expected, int lost)
    {
        var file = Notes(old: enabled ? 3 : 1);
        Policy(enabled, maxVersions);
        var parameters = OfVersion(file, await Oldest(file));

        var shown = Preview(await ((IConfirmableOperation)RestoreOp()).PreviewAsync(Ai, parameters, default), out var question);

        Assert.Equal(expected, question);
        Assert.Equal(lost, shown.GetProperty("affectedVersions").GetInt32());
    }

    [Fact]
    public async Task No_question_about_what_an_AI_may_not_write_or_restore()
    {
        var file = Notes(old: 1);
        var restore = OfVersion(file, await Oldest(file));
        var write = Json(new { parentId = _docs.Id.Value, name = "notas.txt", onConflict = "new_version", sha256 = HashOf("nuevo").Value, size = 5 });
        MoveDocsUnderADeviceRoot();

        var refused = new[]
        {
            await ((IConfirmableOperation)WriteOp()).PreviewAsync(Ai, write, default),
            await ((IConfirmableOperation)RestoreOp()).PreviewAsync(Ai, restore, default),
        };

        Assert.All(refused, r => Assert.Equal("device_root_read_only_for_ai", Assert.IsType<ConfirmationPreview.Rejected>(r).Code));
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(10, true)]
    public async Task Restoring_without_loss_runs_only_if_nothing_would_be_lost(int maxVersions, bool runs)
    {
        var file = Notes(old: 3);
        Policy(enabled: true, maxVersions);

        var restored = await Management().RestoreWithoutLossAsync(Ai, file.Id.Value, (await Oldest(file)).Id.Value, null, default);

        Assert.Equal(runs, restored is not null);
        Assert.Equal(runs ? 5 : 4, (await _versions.ListAsync(file.Id, default)).Count);
    }

    private sealed class HookedUnitOfWork(IStorageUnitOfWork inner, Action before) : IStorageUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
        {
            // The first transactions belong to the storing of the Blob: the hook waits for the one that commits the Version.
            return inner.ExecuteAsync(async token =>
            {
                before();
                return await work(token);
            }, ct);
        }

        public Task<T> WithSavepointAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => inner.WithSavepointAsync(work, ct);
    }
}
