using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Restore;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;
using DeviceCloud.Unit.Tests.Backup.Jobs;

namespace DeviceCloud.Unit.Tests.Backup.Restore;

/// <summary>Issue 0185 (backup.md 15.3 and 15.4): the use case that opens the content of a Version for the Device.</summary>
public sealed class RestoreContentTests
{
    private const string Hash = "abc123";

    private static readonly Guid Version = Guid.NewGuid();

    private sealed class Tracked(long size) : MemoryStream
    {
        public long Size => size;
        public bool Disposed { get; private set; }
        public VersionRange? Range { get; set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private static List<Tracked> Holds(RestoreWorld w, long size = 100, bool trashed = false, Exception? failure = null)
    {
        var streams = new List<Tracked>();
        w.Opened = new VersionReadResult.Found((range, _) =>
        {
            if (failure is not null) throw failure;
            var stream = new Tracked(size) { Range = range };
            streams.Add(stream);
            return Task.FromResult<Stream>(stream);
        }, size, Hash, w.File, trashed);
        return streams;
    }

    private static Task<RestoreContentOutcome> OpenAsync(RestoreWorld w, RestoreByteRange? range = null) =>
        w.Content().ExecuteAsync(w.Device, Version, range, "10.0.0.9", default);

    // Escenario: descarga completa
    [Fact]
    public async Task The_whole_content_of_a_Version_under_a_DeviceRoot_is_opened()
    {
        var w = new RestoreWorld();
        var streams = Holds(w);

        var result = await OpenAsync(w);

        Assert.True(result.IsOk, result.Code);
        var content = result.Value!;
        Assert.Equal((0L, 100L, 100L, false, Hash, "a.txt"),
            (content.Offset, content.Length, content.TotalSize, content.Partial, content.Sha256, content.FileName));
        Assert.Null(Assert.Single(streams).Range);
        Assert.Equal([Version], w.OpenedVersions);
    }

    // Escenario: la comprobacion de DeviceRoot va antes de Storage
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Version_that_does_not_hang_from_a_DeviceRoot_of_the_Device_is_version_not_found_without_asking_Storage(bool unknown)
    {
        var w = new RestoreWorld();
        Holds(w);
        w.KnownVersion = !unknown;
        w.VersionNode = w.Elsewhere;

        var result = await OpenAsync(w);

        Assert.Equal("version_not_found", result.Code);
        Assert.Empty(w.OpenedVersions);
        var entry = Assert.Single(w.Jobs.Audit.Records);
        Assert.Equal(("backup.access.denied", AuditOutcome.Denied), (entry.Action, entry.Outcome));
        Assert.Equal((unknown ? (Guid?)null : w.Elsewhere, (Guid?)w.Jobs.DeviceId, "10.0.0.9"), (entry.NodeId, entry.TargetId, entry.SourceAddress));
        Assert.Equal("backup.restore.content", entry.Details["operation"]);
    }

    // Escenario: Version de un File en la papelera
    [Fact]
    public async Task A_File_in_the_trash_under_an_active_DeviceRoot_is_served()
    {
        var w = new RestoreWorld { FileState = StorageNodeState.Trashed };
        Holds(w, trashed: true);

        var result = await OpenAsync(w);

        Assert.True(result.IsOk, result.Code);
    }

    // Review of 0185: the refusal of Storage is also a denial of the restore.
    [Fact]
    public async Task What_Storage_refuses_to_open_is_audited_as_denied()
    {
        var w = new RestoreWorld { Opened = new VersionReadResult.NotFound() };

        await OpenAsync(w);

        var entry = Assert.Single(w.Jobs.Audit.Records);
        Assert.Equal(("backup.access.denied", (Guid?)w.File, (Guid?)w.Jobs.DeviceId), (entry.Action, entry.NodeId, entry.TargetId));
    }

    [Theory]
    [InlineData(false, "version_not_found")]
    [InlineData(true, "blob_missing")]
    public async Task What_Storage_cannot_open_is_a_code_and_takes_no_slot(bool missingBlob, string code)
    {
        var w = new RestoreWorld { Settings = new() { MaxConcurrentRestoreDownloadsPerDevice = 1 } };
        w.Opened = missingBlob ? new VersionReadResult.BlobMissing() : new VersionReadResult.NotFound();

        var result = await OpenAsync(w);

        Assert.Equal(code, result.Code);
        Assert.NotNull(w.Gate.TryEnter(w.Jobs.DeviceId, 1));
        Assert.DoesNotContain(w.Jobs.Audit.Records, r => r.Action == "backup.restore.content_read");
    }

    [Theory]
    [InlineData(10L, null, null, 10L, 90L)]
    [InlineData(10L, 19L, null, 10L, 10L)]
    [InlineData(90L, 500L, null, 90L, 10L)]
    [InlineData(null, null, 30L, 70L, 30L)]
    [InlineData(null, null, 500L, 0L, 100L)]
    public async Task A_range_is_cut_to_the_content(long? first, long? last, long? suffix, long offset, long length)
    {
        var w = new RestoreWorld();
        var streams = Holds(w);

        var result = await OpenAsync(w, new RestoreByteRange(first, last, suffix));

        Assert.True(result.IsOk, result.Code);
        Assert.Equal((offset, length, true), (result.Value!.Offset, result.Value.Length, result.Value.Partial));
        Assert.Equal(new VersionRange(offset, length), Assert.Single(streams).Range);
    }

    // Escenario: rango fuera del contenido
    [Theory]
    [InlineData(100L, null, null, 100L)]
    [InlineData(200L, 300L, null, 100L)]
    [InlineData(null, null, 0L, 100L)]
    [InlineData(0L, null, null, 0L)]
    public async Task A_range_outside_the_content_is_range_not_satisfiable_and_takes_no_slot(long? first, long? last, long? suffix, long size)
    {
        var w = new RestoreWorld { Settings = new() { MaxConcurrentRestoreDownloadsPerDevice = 1 } };
        var streams = Holds(w, size);

        var result = await OpenAsync(w, new RestoreByteRange(first, last, suffix));

        Assert.Equal(("range_not_satisfiable", size), (result.Code, result.TotalSize));
        Assert.Empty(streams);
        Assert.NotNull(w.Gate.TryEnter(w.Jobs.DeviceId, 1));
        Assert.Empty(w.Jobs.Audit.Records);
    }

    // Escenario: cuatro descargas en curso y una quinta
    [Fact]
    public async Task The_fifth_simultaneous_download_is_too_many_downloads_and_a_disposed_one_frees_its_slot()
    {
        var w = new RestoreWorld();
        var streams = Holds(w);
        var open = new List<RestoreContent>();
        for (var i = 0; i < 4; i++)
        {
            var result = await OpenAsync(w);
            Assert.True(result.IsOk, result.Code);
            open.Add(result.Value!);
        }

        var fifth = await OpenAsync(w);

        Assert.Equal("too_many_downloads", fifth.Code);
        Assert.Equal(4, streams.Count);

        await open[0].DisposeAsync();
        await open[0].DisposeAsync();
        Assert.True(streams[0].Disposed);
        Assert.True((await OpenAsync(w)).IsOk);
        Assert.Equal("too_many_downloads", (await OpenAsync(w)).Code);
    }

    [Fact]
    public async Task A_content_that_cannot_be_opened_frees_its_slot()
    {
        var w = new RestoreWorld { Settings = new() { MaxConcurrentRestoreDownloadsPerDevice = 1 } };
        Holds(w, failure: new IOException("disk"));

        await Assert.ThrowsAsync<IOException>(() => OpenAsync(w));

        Assert.NotNull(w.Gate.TryEnter(w.Jobs.DeviceId, 1));
    }

    [Fact]
    public void The_slots_are_counted_by_Device()
    {
        var gate = new RestoreDownloadGate();
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());

        var first = gate.TryEnter(a, 1);
        Assert.NotNull(first);
        Assert.Null(gate.TryEnter(a, 1));
        Assert.NotNull(gate.TryEnter(b, 1));

        first.Dispose();
        Assert.NotNull(gate.TryEnter(a, 1));
    }

    // Escenario: auditoria agregada de las lecturas de contenido
    [Fact]
    public async Task A_served_content_is_audited_with_the_DeviceRoot_the_count_and_the_bytes_served()
    {
        var w = new RestoreWorld();
        Holds(w);

        await OpenAsync(w, new RestoreByteRange(40, null, null));

        var entry = Assert.Single(w.Jobs.Audit.Records);
        Assert.Equal(("backup.restore.content_read", AuditOutcome.Succeeded), (entry.Action, entry.Outcome));
        Assert.Equal((PrincipalType.Device.ToString(), w.Jobs.DeviceId), (entry.Principal.Type.ToString(), entry.Principal.Id!.Value));
        Assert.Equal((w.Root, (Guid?)null, "10.0.0.9"), (entry.NodeId!.Value, entry.TargetId, entry.SourceAddress));
        Assert.Equal(("1", "60"), (entry.Details["count"], entry.Details["bytes"]));
        Assert.Equal(JobWorld.Now, entry.At);
    }
}
