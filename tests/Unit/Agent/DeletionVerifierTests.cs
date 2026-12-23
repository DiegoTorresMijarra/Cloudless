using System.Text;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>A deletion is reported only if it is certain just before the batch is sent (agente-pc.md 4.7).</summary>
public sealed class DeletionVerifierTests
{
    private const string Source = "/mnt/disk/photos";
    private static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Then = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Candidates = ["gone.txt", "sub/deep/a.txt"];

    private readonly InMemoryFileSystem _files = new();
    private readonly FaultyFileSystem _faulty;

    public DeletionVerifierTests()
    {
        _faulty = new FaultyFileSystem(_files);
        _files.AddDirectory(new LocalPath("/mnt/disk"));
        _files.Mount(new LocalPath("/mnt/disk"), new VolumeInfo("ext4", "uuid-a", false, true));
        Write("keep.txt");
        Write("sub/deep/a.txt");
    }

    [Fact]
    public async Task A_file_that_is_not_there_is_gone_and_one_that_is_back_is_not()
    {
        Assert.Equal(["gone.txt"], await VerifyAsync());
    }

    [Fact]
    public async Task A_missing_folder_is_gone_when_an_ancestor_is_there_without_it()
    {
        _files.Remove(At("sub"));

        Assert.Equal(Candidates, await VerifyAsync());
    }

    [Theory]
    [InlineData("ancestor became a link")]
    [InlineData("ancestor became a file")]
    [InlineData("ancestor unreadable")]
    [InlineData("parent unreadable")]
    [InlineData("lstat fails")]
    [InlineData("lstat times out")]
    [InlineData("lstat finds it under another case")]
    public async Task What_cannot_be_established_is_not_gone(string doubt)
    {
        var state = await StateAsync();
        _files.Remove(At("sub/deep/a.txt"));
        switch (doubt)
        {
            case "ancestor became a link":
                _files.Remove(At("sub"));
                _files.AddDirectory(new LocalPath("/mnt/disk/elsewhere"));
                _files.AddLink(At("sub"), new LocalPath("/mnt/disk/elsewhere"));
                break;
            case "ancestor became a file":
                _files.Remove(At("sub"));
                Write("sub");
                break;
            case "ancestor unreadable":
                _files.DenyRead(At("sub"));
                break;
            case "parent unreadable":
                _files.DenyRead(At("sub/deep"));
                break;
            case "lstat fails":
                _faulty.OnStat = p => { if (p == At("sub/deep/a.txt")) throw new IOException(); };
                break;
            case "lstat times out":
                _faulty.OnStat = p => { if (p == At("sub/deep/a.txt")) throw new OperationCanceledException(); };
                break;
            default:
                _faulty.Aliases = p => p == At("sub/deep/a.txt")
                    ? new FsEntry("A.txt", p, FsEntryType.File, 1, Then, FsEntryAttributes.None, null)
                    : null;
                break;
        }

        Assert.Equal(["gone.txt"], await VerifyAsync(state));
    }

    [Theory]
    [InlineData("memory removed")]
    [InlineData("another volume")]
    [InlineData("root recreated")]
    [InlineData("root missing")]
    [InlineData("probe fails")]
    [InlineData("probe times out")]
    [InlineData("root unreadable")]
    [InlineData("root empty")]
    [InlineData("removed during the check")]
    public async Task With_a_root_that_is_not_the_one_of_the_baseline_nothing_is_gone(string change)
    {
        var state = await StateAsync();
        Assert.Equal(["gone.txt"], await VerifyAsync(state));
        switch (change)
        {
            case "memory removed":
                _files.Unmount(new LocalPath("/mnt/disk"));
                break;
            case "another volume":
                _files.Unmount(new LocalPath("/mnt/disk"));
                _files.Mount(new LocalPath("/mnt/disk"), new VolumeInfo("ext4", "uuid-b", false, true));
                Write("keep.txt");
                break;
            case "root recreated":
                _files.Remove(new LocalPath(Source));
                Write("keep.txt");
                break;
            case "root missing":
                _files.Remove(new LocalPath(Source));
                break;
            case "probe fails":
                _faulty.OnProbe = (_, _) => throw new IOException();
                break;
            case "probe times out":
                _faulty.OnProbe = (_, _) => throw new OperationCanceledException();
                break;
            case "root unreadable":
                _files.DenyRead(new LocalPath(Source));
                break;
            case "root empty":
                _files.Remove(At("keep.txt"));
                _files.Remove(At("sub"));
                break;
            default:
                _faulty.OnStat = _ => _files.Unmount(new LocalPath("/mnt/disk"));
                break;
        }

        Assert.Empty(await VerifyAsync(state));
    }

    [Fact]
    public async Task The_root_is_probed_once_per_batch()
    {
        var state = await StateAsync();
        var before = _faulty.Probes;
        _files.Remove(At("sub"));

        Assert.Equal(Candidates, await VerifyAsync(state));
        Assert.Equal(before + 1, _faulty.Probes);
    }

    [Fact]
    public async Task Without_a_baseline_nothing_is_gone()
    {
        var state = await StateAsync();
        Assert.Equal(["gone.txt"], await VerifyAsync(state));

        Assert.Empty(await VerifyAsync(state with { Baseline = BaselineState.None }));
        Assert.Empty(await VerifyAsync(state with { RootIdentity = null }));
    }

    private static LocalPath At(string relative) => new($"{Source}/{relative}");

    private void Write(string relative) => _files.WriteFile(At(relative), Encoding.UTF8.GetBytes("x"));

    private async Task<SourceState> StateAsync()
    {
        var probe = await _files.ProbeSourceRootAsync(new LocalPath(Source), CancellationToken.None);
        return new SourceState(
            Job, 0, "Docs", Source, Guid.Empty, probe.Identity, BaselineState.Established, Then, true, null, false,
            SourceProbeState.Ok, 1);
    }

    private async Task<string[]> VerifyAsync(SourceState? state = null)
    {
        state ??= await StateAsync();
        var entries = Candidates
            .Select(p => new IndexEntry(Job, "Docs", p, 1, Then, "hash", null, IndexEntryState.Confirmed, null, Guid.Empty, Then))
            .ToArray();
        var gone = await new DeletionVerifier(_faulty).VerifyAsync(new LocalPath(Source), state, entries, CancellationToken.None);
        return [.. gone.Select(e => e.RelativePath)];
    }
}
