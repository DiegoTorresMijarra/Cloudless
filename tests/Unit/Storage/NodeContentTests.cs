using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0057 (storage.md 5.2, 9.2), application layer (ADR-0017): download of content and history of Versions with fakes of every port.</summary>
public class NodeContentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T10 = Now;
    private static readonly DateTimeOffset T09 = Now.AddHours(-1);

    /// <summary>A Blob store that serves the bytes it holds and records the range it was asked for.</summary>
    private sealed class ReadingBlobStore : IBlobStore
    {
        public Dictionary<BlobHash, byte[]> Objects { get; } = [];
        public List<ByteRange?> Ranges { get; } = [];

        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Objects.ContainsKey(hash));
        public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct)
        {
            Ranges.Add(range);
            if (!Objects.TryGetValue(hash, out var bytes))
                throw new BlobNotFoundException(hash);
            var slice = range is { } r ? bytes.AsMemory((int)r.Offset, (int)Math.Min(r.Length, bytes.Length - r.Offset)) : bytes.AsMemory();
            return Task.FromResult<Stream>(new MemoryStream(slice.ToArray()));
        }

        public Task DeleteAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class PolicyAuthorization(Func<CurrentPrincipal, string, AuthorizationDecision> decide) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult(decide(principal, action));
    }

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeVersions _versions = new();
    private readonly ReadingBlobStore _blobs = new();
    private readonly FakeAuditLog _audit = new();
    private readonly NodeContent _sut;
    private readonly Guid _lucia = Guid.NewGuid();
    private readonly Guid _tokenId = Guid.NewGuid();
    private readonly Guid _historian = Guid.NewGuid();
    private readonly Node _file;
    private readonly Node _folder;
    private readonly FileVersion _old;
    private readonly FileVersion _current;
    private readonly byte[] _oldBytes = [1, 2, 3];
    private readonly byte[] _currentBytes = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();

    public NodeContentTests()
    {
        var tree = new TreeBuilder("Lucía");
        _folder = TreeBuilder.Child(tree.Root, [], "Fotos");
        _file = TreeBuilder.Child(tree.Root, [], "a.jpg", NodeKind.File);
        _nodes.Nodes[tree.Root.Id] = tree.Root;
        _nodes.Nodes[_folder.Id] = _folder;
        _nodes.Nodes[_file.Id] = _file;

        _old = Version(_file.Id, 'a', _oldBytes, T09, isCurrent: false);
        _current = Version(_file.Id, 'b', _currentBytes, T10, isCurrent: true);
        _versions.All.AddRange([_old, _current]);
        _blobs.Objects[_old.BlobHash] = _oldBytes;
        _blobs.Objects[_current.BlobHash] = _currentBytes;

        var time = new FakeTimeProvider(Now);
        _sut = new NodeContent(_nodes, _versions, _blobs, new NodeAccessGuard(new PolicyAuthorization(Decide), _audit, time), _audit, time);
    }

    /// <summary>"lucia" (the owner) may do anything; her Token only <c>read</c>; anyone else nothing; a superadmin everything, audited.</summary>
    private AuthorizationDecision Decide(CurrentPrincipal principal, string action) => principal switch
    {
        { Role: GlobalRole.Superadmin } => new AuthorizationDecision.Allowed(true),
        { Type: PrincipalType.Token } when principal.UserId == _lucia =>
            action == NodeActions.Read ? new AuthorizationDecision.Allowed(false) : new AuthorizationDecision.Denied(DenialReason.NotPermitted),
        _ when principal.UserId == _historian => action == NodeActions.History ? new AuthorizationDecision.Allowed(false) : new AuthorizationDecision.Denied(DenialReason.NotPermitted),
        _ when principal.UserId == _lucia => new AuthorizationDecision.Allowed(false),
        _ => new AuthorizationDecision.Denied(DenialReason.NotPermitted),
    };

    private static BlobHash H(char c) => new(new string(c, 64));

    private static FileVersion Version(NodeId node, char hash, byte[] bytes, DateTimeOffset mtime, bool isCurrent, PrincipalRef? by = null, DeviceId? device = null, FileVersionId? restoredFrom = null) =>
        new(FileVersionId.New(), node, H(hash), bytes.Length, mtime, mtime.AddMinutes(1), by ?? PrincipalRef.ForUser(new UserId(Guid.NewGuid())), device, isCurrent, null, restoredFrom);

    private CurrentPrincipal Lucia() => new(PrincipalType.User, _lucia, _lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private CurrentPrincipal LuciaToken() => new(PrincipalType.Token, _tokenId, _lucia, GlobalRole.User, new TokenScope([Guid.NewGuid()], [NodeActions.Read]), null, null);

    private static CurrentPrincipal Pablo() { var id = Guid.NewGuid(); return new(PrincipalType.User, id, id, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa); }

    private static async Task<NodeException> Fails(Func<Task> action) => await Assert.ThrowsAnyAsync<NodeException>(action);

    private static async Task<byte[]> ReadAll(ContentDownload download)
    {
        await using (download)
        {
            using var buffer = new MemoryStream();
            await download.Content.CopyToAsync(buffer);
            return buffer.ToArray();
        }
    }

    // Escenario: descargar la Versión actual
    [Fact]
    public async Task The_current_Version_is_streamed_whole_with_its_hash_and_the_original_name()
    {
        var download = await _sut.DownloadAsync(Lucia(), _file.Id.Value, null, null, null, default);

        Assert.Equal(_current.Id.Value, download.VersionId);
        Assert.Equal(_current.BlobHash.Value, download.Hash);
        Assert.Equal("a.jpg", download.FileName);
        Assert.Equal((100L, 0L, 100L, false), (download.TotalSize, download.Offset, download.Length, download.IsPartial));
        Assert.Equal([null], _blobs.Ranges); // no range: the Blob is read whole, never sliced in memory
        Assert.Equal(_currentBytes, await ReadAll(download));
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task Asking_for_the_current_Version_by_id_needs_only_read()
    {
        var download = await _sut.DownloadAsync(LuciaToken(), _file.Id.Value, _current.Id.Value, null, null, default);

        Assert.Equal(_currentBytes, await ReadAll(download));
        Assert.Empty(_audit.Records);
    }

    // Escenario: descarga por rango
    [Theory]
    [InlineData(10L, 19L, null, 10L, 10L)]
    [InlineData(90L, null, null, 90L, 10L)]
    [InlineData(90L, 5000L, null, 90L, 10L)]
    [InlineData(null, null, 7L, 93L, 7L)]
    [InlineData(null, null, 5000L, 0L, 100L)]
    [InlineData(0L, 99L, null, 0L, 100L)]
    public async Task A_single_range_is_resolved_against_the_size_and_only_those_bytes_are_read(long? first, long? last, long? suffix, long offset, long length)
    {
        var download = await _sut.DownloadAsync(Lucia(), _file.Id.Value, null, new ContentRangeRequest(first, last, suffix), null, default);

        Assert.True(download.IsPartial);
        Assert.Equal((100L, offset, length), (download.TotalSize, download.Offset, download.Length));
        Assert.Equal([new ByteRange(offset, length)], _blobs.Ranges);
        Assert.Equal(_currentBytes.Skip((int)offset).Take((int)length).ToArray(), await ReadAll(download));
    }

    // Escenario: rango fuera del tamaño
    [Theory]
    [InlineData(100L, null, null)]
    [InlineData(20_000_000L, null, null)]
    [InlineData(null, null, 0L)]
    public async Task A_range_that_starts_past_the_end_is_range_not_satisfiable_and_the_Blob_is_not_opened(long? first, long? last, long? suffix)
    {
        var failure = await Fails(() => _sut.DownloadAsync(Lucia(), _file.Id.Value, null, new ContentRangeRequest(first, last, suffix), null, default));

        Assert.Equal("range_not_satisfiable", failure.Code);
        Assert.Equal(100L, failure.Extensions!["size"]);
        Assert.Empty(_blobs.Ranges);
    }

    [Fact]
    public async Task An_empty_file_is_served_whole_but_any_range_is_not_satisfiable()
    {
        var empty = Version(_file.Id, 'e', [], T10.AddHours(1), isCurrent: true);
        _versions.All[_versions.All.IndexOf(_current)] = _current with { IsCurrent = false };
        _versions.All.Add(empty);
        _blobs.Objects[empty.BlobHash] = [];

        var whole = await _sut.DownloadAsync(Lucia(), _file.Id.Value, null, null, null, default);
        Assert.Equal((0L, false), (whole.Length, whole.IsPartial));
        Assert.Empty(await ReadAll(whole));

        var failure = await Fails(() => _sut.DownloadAsync(Lucia(), _file.Id.Value, null, new ContentRangeRequest(0, null, null), null, default));
        Assert.Equal("range_not_satisfiable", failure.Code);
    }

    // Escenario: Versión anterior sin history
    [Fact]
    public async Task A_previous_Version_needs_history_and_a_Token_with_only_read_is_denied_and_audited_while_the_current_one_is_served()
    {
        var failure = await Fails(() => _sut.DownloadAsync(LuciaToken(), _file.Id.Value, _old.Id.Value, null, "10.0.0.5", default));

        Assert.Equal("node_action_denied", failure.Code);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied, _file.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal("history", record.Details["action"]);
        Assert.Equal([], _blobs.Ranges);

        Assert.Equal(_currentBytes, await ReadAll(await _sut.DownloadAsync(LuciaToken(), _file.Id.Value, null, null, null, default)));
    }

    [Fact]
    public async Task The_owner_downloads_a_previous_Version_with_history()
    {
        var download = await _sut.DownloadAsync(Lucia(), _file.Id.Value, _old.Id.Value, null, null, default);

        Assert.Equal(_old.BlobHash.Value, download.Hash);
        Assert.Equal(_oldBytes, await ReadAll(download));
    }

    [Fact]
    public async Task A_versionId_of_another_Node_or_unknown_is_version_not_found()
    {
        var other = TreeBuilder.Child(_nodes.Nodes.Values.First(n => n.ParentId is null), [], "b.jpg", NodeKind.File);
        _nodes.Nodes[other.Id] = other;
        var foreign = Version(other.Id, 'c', [9], T10, isCurrent: true);
        _versions.All.Add(foreign);

        var stranger = await Fails(() => _sut.DownloadAsync(Lucia(), _file.Id.Value, foreign.Id.Value, null, null, default));
        var unknown = await Fails(() => _sut.DownloadAsync(Lucia(), _file.Id.Value, Guid.NewGuid(), null, null, default));

        Assert.Equal(["version_not_found", "version_not_found"], [stranger.Code, unknown.Code]);
    }

    // Escenario: carpeta
    [Fact]
    public async Task A_folder_has_no_content_and_no_history()
    {
        var download = await Fails(() => _sut.DownloadAsync(Lucia(), _folder.Id.Value, null, null, null, default));
        var list = await Fails(() => _sut.ListVersionsAsync(Lucia(), _folder.Id.Value, null, default));

        Assert.Equal(["not_a_file", "not_a_file"], [download.Code, list.Code]);
    }

    [Fact]
    public async Task An_unknown_Node_is_node_not_found_before_any_authorization_or_audit()
    {
        Assert.Equal("node_not_found", (await Fails(() => _sut.DownloadAsync(Lucia(), Guid.NewGuid(), null, null, null, default))).Code);
        Assert.Equal("node_not_found", (await Fails(() => _sut.ListVersionsAsync(Lucia(), Guid.NewGuid(), null, default))).Code);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_user_without_relation_is_denied_to_download_and_to_list_and_both_are_audited()
    {
        var pablo = Pablo();

        var download = await Fails(() => _sut.DownloadAsync(pablo, _file.Id.Value, null, null, null, default));
        var list = await Fails(() => _sut.ListVersionsAsync(pablo, _file.Id.Value, null, default));

        Assert.Equal(["node_action_denied", "node_action_denied"], [download.Code, list.Code]);
        Assert.Equal(2, _audit.Records.Count);
        Assert.All(_audit.Records, r => Assert.Equal(StorageAuditActions.AccessDenied, r.Action));
        Assert.Empty(_blobs.Ranges);
    }

    [Fact]
    public async Task A_superadmin_reading_a_foreign_Space_is_audited()
    {
        var root = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

        await using var download = await _sut.DownloadAsync(root, _file.Id.Value, null, null, null, default);

        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.SuperadminAccess, _file.Id.Value), (record.Action, record.NodeId));
        Assert.Equal("read", record.Details["action"]);
    }

    // Decision 1 of 0057 (storage.md 5.2, 12.4; authorization.md 2: explicit permissions, no implications): a previous Version needs history ONLY.
    [Fact]
    public async Task A_principal_with_history_but_without_read_downloads_a_previous_Version_and_not_the_current_one()
    {
        var historian = new CurrentPrincipal(PrincipalType.User, _historian, _historian, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

        Assert.Equal(_oldBytes, await ReadAll(await _sut.DownloadAsync(historian, _file.Id.Value, _old.Id.Value, null, null, default)));
        Assert.Empty(_audit.Records);

        var failure = await Fails(() => _sut.DownloadAsync(historian, _file.Id.Value, null, null, null, default));
        Assert.Equal("node_action_denied", failure.Code);
        Assert.Equal("read", Assert.Single(_audit.Records).Details["action"]);
    }

    [Fact]
    public async Task A_superadmin_downloading_a_previous_Version_of_a_foreign_Space_leaves_one_audit_entry_for_history()
    {
        var root = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

        await using var download = await _sut.DownloadAsync(root, _file.Id.Value, _old.Id.Value, null, null, default);

        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.SuperadminAccess, _file.Id.Value), (record.Action, record.NodeId));
        Assert.Equal("history", record.Details["action"]);
    }

    [Fact]
    public async Task A_previous_Version_unknown_to_a_principal_without_history_is_denied_not_version_not_found()
    {
        var pablo = Pablo();

        var known = await Fails(() => _sut.DownloadAsync(pablo, _file.Id.Value, _old.Id.Value, null, null, default));
        var unknown = await Fails(() => _sut.DownloadAsync(pablo, _file.Id.Value, Guid.NewGuid(), null, null, default));

        Assert.Equal(["node_action_denied", "node_action_denied"], [known.Code, unknown.Code]);
    }

    // RFC 9110 13.1.5: a Range with an If-Range that is not exactly the strong ETag is ignored and the whole content is served.
    [Theory]
    [InlineData("\"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc\"")]
    [InlineData("W/\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\"")]
    [InlineData("Wed, 21 Oct 2026 07:28:00 GMT")]
    [InlineData("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
    public async Task A_range_with_an_If_Range_that_does_not_match_the_ETag_is_ignored_and_the_whole_content_is_served(string ifRange)
    {
        var download = await _sut.DownloadAsync(Lucia(), _file.Id.Value, null, new ContentRangeRequest(10, 19, null, ifRange), null, default);

        Assert.False(download.IsPartial);
        Assert.Equal((0L, 100L), (download.Offset, download.Length));
        Assert.Equal([null], _blobs.Ranges);
        Assert.Equal(_currentBytes, await ReadAll(download));
    }

    [Fact]
    public async Task A_range_with_an_If_Range_equal_to_the_strong_ETag_is_honoured()
    {
        var download = await _sut.DownloadAsync(Lucia(), _file.Id.Value, null, new ContentRangeRequest(10, 19, null, $"\"{_current.BlobHash.Value}\""), null, default);

        Assert.True(download.IsPartial);
        Assert.Equal(_currentBytes.Skip(10).Take(10).ToArray(), await ReadAll(download));
    }

    [Fact]
    public async Task An_unsatisfiable_range_with_a_stale_If_Range_is_ignored_and_not_416()
    {
        var download = await _sut.DownloadAsync(Lucia(), _file.Id.Value, null, new ContentRangeRequest(5000, null, null, "\"stale\""), null, default);

        Assert.False(download.IsPartial);
        Assert.Equal(_currentBytes, await ReadAll(download));
    }

    /// <summary>An audit log that, like the real one under a client that disconnects, refuses to write with a cancelled token.</summary>
    private sealed class CancellationAwareAudit : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task The_blob_missing_audit_is_written_even_if_the_client_has_already_disconnected()
    {
        _blobs.Objects.Remove(_current.BlobHash);
        var audit = new CancellationAwareAudit();
        var time = new FakeTimeProvider(Now);
        var sut = new NodeContent(_nodes, _versions, _blobs, new NodeAccessGuard(new PolicyAuthorization(Decide), audit, time), audit, time);
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();

        await Assert.ThrowsAsync<BlobMissingException>(() => sut.DownloadAsync(Lucia(), _file.Id.Value, null, null, null, aborted.Token));

        Assert.Equal(StorageAuditActions.GcBlobMissing, Assert.Single(audit.Records).Action);
    }

    // Escenario: Blob ausente del motor
    [Fact]
    public async Task A_Blob_missing_from_the_engine_is_blob_missing_audited_and_reveals_nothing_to_the_client()
    {
        _blobs.Objects.Remove(_current.BlobHash);

        var failure = await Assert.ThrowsAsync<BlobMissingException>(() => _sut.DownloadAsync(Lucia(), _file.Id.Value, null, null, "10.0.0.5", default));

        Assert.Equal("blob_missing", failure.Code);
        Assert.DoesNotContain(_current.BlobHash.Value, failure.Message);
        Assert.Equal((_current.BlobHash.Value, _current.Id.Value), (failure.Hash, failure.VersionId));
        var record = Assert.Single(_audit.Records);
        Assert.Equal((StorageAuditActions.GcBlobMissing, AuditOutcome.Failed, _file.Id.Value), (record.Action, record.Outcome, record.NodeId));
        Assert.Equal(_current.BlobHash.Value, record.Details["hash"]);
        Assert.Equal(_current.Id.Value.ToString(), record.Details["versionId"]);
        Assert.Equal("10.0.0.5", record.SourceAddress);
    }

    // Escenario: historial
    [Fact]
    public async Task The_history_lists_every_Version_newest_first_with_author_device_size_dates_and_restore_origin()
    {
        var pc = new DeviceId(Guid.NewGuid());
        var phone = new DeviceId(Guid.NewGuid());
        var author = PrincipalRef.ForUser(new UserId(_lucia));
        var device = new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.Device, pc.Value, new UserId(_lucia));
        var restored = Version(_file.Id, 'd', [1, 2], T10.AddHours(2), isCurrent: true, by: author, device: null, restoredFrom: _old.Id);
        _versions.All.Clear();
        _versions.All.AddRange([
            Version(_file.Id, 'a', [1], T09, isCurrent: false, by: device, device: pc),
            Version(_file.Id, 'b', [1, 2, 3], T10, isCurrent: false, by: new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.Device, phone.Value, new UserId(_lucia)), device: phone),
            restored]);

        var list = await _sut.ListVersionsAsync(Lucia(), _file.Id.Value, null, default);

        Assert.Equal([restored.Id.Value, _versions.All[1].Id.Value, _versions.All[0].Id.Value], list.Select(v => v.Id));
        Assert.Equal([true, false, false], list.Select(v => v.IsCurrent));
        Assert.Equal([pc.Value, phone.Value], [list[2].DeviceId, list[1].DeviceId]);
        Assert.Null(list[0].DeviceId);
        Assert.Equal(_old.Id.Value, list[0].RestoredFromVersionId);
        Assert.Equal(new VersionAuthorView("user", _lucia, _lucia), list[0].UploadedBy);
        Assert.Equal(new VersionAuthorView("device", pc.Value, _lucia), list[2].UploadedBy);
        Assert.Equal((3L, T10, T10.AddMinutes(1)), (list[1].Size, list[1].SourceMTime, list[1].UploadedAt));
        Assert.Empty(_audit.Records);
    }

    // Escenario: historial denegado
    [Fact]
    public async Task A_Token_with_only_read_cannot_list_the_history()
    {
        var failure = await Fails(() => _sut.ListVersionsAsync(LuciaToken(), _file.Id.Value, null, default));

        Assert.Equal("node_action_denied", failure.Code);
        Assert.Equal("history", Assert.Single(_audit.Records).Details["action"]);
    }
}
