using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Content;
using DeviceCloud.Unit.Tests.Identity;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0142 (storage.md 12.5): what preparing a ZIP may cost in memory and in concurrent scans.</summary>
public class ZipDownloadsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly ZipDownloadLimiter _limiter = new();
    private readonly CurrentPrincipal _lucia = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
    private readonly Node _root;

    /// <summary>Runs inside the read transaction of the scan.</summary>
    private Action _duringScan = () => { };

    public ZipDownloadsTests()
    {
        var (_, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Personal, new UserId(_lucia.UserId), null, null, 30, Now);
        _nodes.Nodes[root.Id] = root;
        _root = root;
    }

    private sealed class Snapshot(Action during) : IStorageReadSnapshot
    {
        public Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
        {
            during();
            return work(ct);
        }
    }

    private ZipDownloads Sut(Func<ZipSettings, ZipSettings>? zip = null)
    {
        var time = new FakeTimeProvider(Now);
        var defaults = new StorageSettingsSnapshot();
        var settings = new FixedStorageSettings(defaults with { Zip = zip?.Invoke(defaults.Zip) ?? defaults.Zip });
        var audit = new FakeAuditLog();
        return new ZipDownloads(_nodes, new NoVersions(), new NodeAccessGuard(new ScriptedAuthorization(), audit, time), FakeReadQueries.AllowAll,
            new Snapshot(() => _duringScan()), new InMemoryContentTicketStore(time, settings), _limiter, settings, audit, time);
    }

    private Node Folder(Node parent, string name)
    {
        var ancestors = _nodes.GetAncestorsAsync(parent.Id, default).Result.Where(a => a.Depth > 0).Select(a => a.Node).ToList();
        var node = Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create(name), parent, ancestors, 1000, null, Now);
        _nodes.Nodes[node.Id] = node;
        return node;
    }

    private Task<IssuedZipTicket> IssueAsync(ZipDownloads sut) => sut.IssueAsync(_lucia, _root.Id.Value, null, default);

    private bool SlotIsFree()
    {
        using var slot = _limiter.TryAcquire(_lucia.UserId, 1, 1);
        return slot is not null;
    }

    [Fact]
    public async Task The_scan_holds_a_download_slot_and_returns_it_so_the_download_can_start()
    {
        var freeDuringScan = true;
        _duringScan = () => freeDuringScan = SlotIsFree();

        await IssueAsync(Sut());

        Assert.False(freeDuringScan);
        Assert.True(SlotIsFree());
    }

    [Fact]
    public async Task The_slot_is_returned_when_the_scan_fails_or_is_cancelled()
    {
        Folder(_root, "a");
        Folder(_root, "b");
        Assert.Equal("zip_too_large", (await Assert.ThrowsAsync<NodeException>(() => IssueAsync(Sut(z => z with { MaxFiles = 1 })))).Code);
        Assert.True(SlotIsFree());

        _duringScan = () => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => IssueAsync(Sut()));
        Assert.True(SlotIsFree());
    }

    [Fact]
    public async Task Empty_folders_count_as_entries_against_the_maximum()
    {
        Folder(_root, "a");
        Folder(_root, "b");
        Folder(_root, "c");

        var failure = await Assert.ThrowsAsync<NodeException>(() => IssueAsync(Sut(z => z with { MaxFiles = 2 })));

        Assert.Equal("zip_too_large", failure.Code);
        Assert.Equal((3L, 2L), (Convert.ToInt64(failure.Extensions!["fileCount"]), Convert.ToInt64(failure.Extensions["maxFiles"])));
    }

    [Fact]
    public async Task Folders_within_the_maximum_are_prepared_and_the_answer_counts_only_files()
    {
        Folder(_root, "a");
        Folder(_root, "b");

        var issued = await IssueAsync(Sut(z => z with { MaxFiles = 2 }));

        Assert.Equal(0, issued.FileCount);
    }

    [Fact]
    public async Task Paths_that_add_up_to_too_many_characters_are_zip_too_large()
    {
        var folder = _root;
        for (var i = 0; i < 100; i++)
            folder = Folder(folder, new string('d', 200));
        for (var i = 0; i < 200; i++)
            Folder(folder, $"leaf{i:D3}");

        var failure = await Record.ExceptionAsync(() => IssueAsync(Sut()));

        Assert.Equal("zip_too_large", (failure as NodeException)?.Code);
        var extensions = ((NodeException)failure!).Extensions!;
        Assert.Equal(4_000_000L, Convert.ToInt64(extensions["maxPathCharacters"]));
        Assert.True(Convert.ToInt64(extensions["pathCharacters"]) > 4_000_000L);
    }
}
