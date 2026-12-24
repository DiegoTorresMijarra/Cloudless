using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class ScanEngineTests
{
    private const string Source = "/home/user/docs";
    private static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Then = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private InMemoryFileSystem _files = new();
    private readonly FakeProcessEnvironment _environment = new();
    private readonly List<IndexEntry> _index = [];
    private readonly List<string> _opened = [];
    private Action<LocalPath>? _onListing;
    private readonly List<string> _listed = [];

    [Fact]
    public async Task A_name_marked_as_undecodable_is_an_invalid_name_and_is_not_walked_into()
    {
        Write("odd.txt", "a");
        Write("folder/inside.txt", "a");
        Write("fine.txt", "a");
        _files.SetAttributes(At("odd.txt"), FsEntryAttributes.UndecodableName);
        _files.SetAttributes(At("folder"), FsEntryAttributes.UndecodableName);

        var result = await ScanAsync();

        Assert.Equal(["fine.txt"], Paths(result));
        Assert.Equal(
            [new ScanIssue(ClientIssueCodes.InvalidName, "folder"), new ScanIssue(ClientIssueCodes.InvalidName, "odd.txt")],
            result.Issues.OrderBy(i => i.RelativePath, StringComparer.Ordinal));
        Assert.DoesNotContain(At("odd.txt").Value, _opened);
    }

    [Fact]
    public async Task Only_new_and_changed_files_are_hashed_and_proposed()
    {
        Write("a.txt", "a");
        Write("b.txt", "b");
        await ConfirmAsync("a.txt", "b.txt");
        Write("b.txt", "B", Then.AddMinutes(1));
        Write("c.txt", "c");

        var result = await ScanAsync();

        Assert.Equal(["b.txt", "c.txt"], Paths(result));
        Assert.Equal([Hash("B"), Hash("c")], result.Candidates.Select(c => c.Sha256));
        Assert.Equal(["a.txt", "b.txt", "c.txt"], result.SeenPaths.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("a.txt", _opened);
        Assert.True(result.IsComplete);
        Assert.Empty(result.Issues);
        Assert.Empty(result.ForgottenPaths);
    }

    [Fact]
    public async Task A_modification_time_that_goes_backwards_is_a_change()
    {
        Write("a.txt", "a");
        await ConfirmAsync("a.txt");
        _files.SetLastWriteTime(At("a.txt"), Then.AddDays(-30));

        var result = await ScanAsync();

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(Then.AddDays(-30), candidate.MTimeUtc);
    }

    [Theory]
    [InlineData("size", true)]
    [InlineData("identity", true)]
    [InlineData("pending", true)]
    [InlineData("deletion reported", true)]
    [InlineData("under a millisecond", false)]
    public async Task The_prefilter_compares_size_time_and_identity_with_the_confirmed_entry(string difference, bool proposed)
    {
        Write("a.txt", "a");
        await ConfirmAsync("a.txt");
        switch (difference)
        {
            case "size":
                Write("a.txt", "aa");
                break;
            case "identity":
                _files.Remove(At("a.txt"));
                Write("a.txt", "a");
                break;
            case "pending":
                _index[0] = _index[0] with { State = IndexEntryState.Pending };
                break;
            case "deletion reported":
                _index[0] = _index[0] with { State = IndexEntryState.DeletionReported };
                break;
            default:
                _files.SetLastWriteTime(At("a.txt"), Then.AddTicks(9_999));
                break;
        }

        var result = await ScanAsync();

        Assert.Equal(proposed ? ["a.txt"] : [], Paths(result));
        Assert.Equal(["a.txt"], result.SeenPaths);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 5000)]
    public async Task The_identity_only_counts_on_a_volume_that_keeps_it(bool stable, int reread)
    {
        var usb = new LocalPath("/media/usb");
        var volume = new VolumeInfo("vfat", "usb-1", IsNetwork: false, FileIdentityStable: stable);
        var names = Enumerable.Range(0, 5000).Select(i => $"f{i:D4}.txt").ToArray();
        _files.Mount(usb, volume);
        foreach (var name in names)
            Write(name, "x", root: usb.Value);
        await ConfirmInAsync(usb.Value, names);
        _files.Unmount(usb);
        _files.Mount(usb, volume);
        foreach (var name in names)
            Write(name, "x", root: usb.Value);

        var result = await ScanAsync(root: usb.Value);

        Assert.Equal(5000, result.SeenPaths.Count);
        Assert.Equal(reread, result.Candidates.Count);
        Assert.Equal(reread, _opened.Count);
    }

    [Fact]
    public async Task The_folders_of_the_agent_are_never_taken_and_are_not_a_problem()
    {
        var home = "/home/user";
        string[] own =
        [
            ".local/state/devicecloud-agent/state.db", ".config/devicecloud-agent/credential",
            ".local/state/devicecloud-agent/logs/agent.log", ".local/share/devicecloud-agent/bin/devicecloud-agent",
        ];
        foreach (var path in own)
            Write(path, path, root: home);
        Write("notes.txt", "n", root: home);
        await ConfirmInAsync(home, own[0]);

        var result = await ScanAsync(Filters(include: ["**"]), home);

        Assert.Equal(["notes.txt"], Paths(result));
        Assert.Equal(["notes.txt"], result.SeenPaths);
        Assert.Equal([own[0]], result.ForgottenPaths);
        Assert.Empty(result.Issues);
        Assert.True(result.IsComplete);
        Assert.DoesNotContain(
            _listed,
            path => path.EndsWith("/devicecloud-agent/bin", StringComparison.Ordinal)
                || path.EndsWith("/state/devicecloud-agent", StringComparison.Ordinal)
                || path.EndsWith("/.config/devicecloud-agent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_folders_of_the_agent_are_recognised_by_their_identity()
    {
        _files.AddLink(new LocalPath("/alias"), new LocalPath("/home"));
        Write(".config/devicecloud-agent/credential", "secret", root: "/home/user");
        Write("notes.txt", "n", root: "/home/user");

        var result = await ScanAsync(root: "/alias/user");

        Assert.Equal(["notes.txt"], Paths(result));
    }

    /// <summary>The root of every btrfs subvolume is inode 256, and ZFS numbers each dataset on its own.</summary>
    [Theory]
    [InlineData("disk-uuid", "0:40", "0:41")]
    [InlineData("", "0:40", "0:41")]
    [InlineData("", null, null)]
    public async Task A_folder_with_the_file_id_of_an_agent_folder_in_another_subvolume_is_backed_up(
        string volume, string? agentDevice, string? otherDevice)
    {
        var id = new FileId("256");
        _files.Mount(new LocalPath("/home"), new VolumeInfo("btrfs", volume, false, true));
        _files.MakeSubvolumeRoot(new LocalPath("/home/user/.config/devicecloud-agent"), id, agentDevice);
        _files.MakeSubvolumeRoot(new LocalPath("/home/user/photos"), id, otherDevice);
        Write("a.jpg", "a", root: "/home/user/photos");
        Write(".config/devicecloud-agent/credential", "secret", root: "/home/user");

        var below = await ScanAsync(root: "/home/user");
        var itself = await ScanAsync(root: "/home/user/photos");

        Assert.Equal(["photos/a.jpg"], Paths(below));
        Assert.Equal(["a.jpg"], Paths(itself));
    }

    [Fact]
    public async Task A_source_inside_a_folder_of_the_agent_takes_nothing()
    {
        const string state = "/home/user/.local/state/devicecloud-agent/logs";
        Write("agent.log", "l", root: state);
        await ConfirmInAsync(state, "agent.log");

        var result = await ScanAsync(root: state);

        Assert.Empty(result.Candidates);
        Assert.Empty(result.SeenPaths);
        Assert.Equal(["agent.log"], result.ForgottenPaths);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task The_temporary_files_of_a_restore_are_not_taken()
    {
        Write("a.txt", "a");
        Write("sub/.dc-restore-a1b2.tmp", "half");

        var result = await ScanAsync();

        Assert.Equal(["a.txt"], Paths(result));
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task What_the_filters_leave_out_is_silent()
    {
        foreach (var path in new[] { "foto.jpg", "tmp/x.jpg", ".oculta.jpg", "nota.txt" })
            Write(path, path);
        await ConfirmAsync("tmp/x.jpg", "nota.txt");

        var result = await ScanAsync(Filters(include: ["**/*.jpg"], exclude: ["tmp/**"], hidden: true));

        Assert.Equal(["foto.jpg"], Paths(result));
        Assert.Equal(["foto.jpg"], result.SeenPaths);
        Assert.Equal(["nota.txt", "tmp/x.jpg"], result.ForgottenPaths.Order(StringComparer.Ordinal));
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task A_question_mark_stands_for_one_character()
    {
        foreach (var path in new[] { "IMG_0001.jpg", "IMG_01.jpg", "IMG_00001.jpg" })
            Write(path, path);

        var result = await ScanAsync(Filters(include: ["IMG_????.jpg"]));

        Assert.Equal(["IMG_0001.jpg"], Paths(result));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Patterns_ignore_case_only_where_names_do(bool windows, int candidates)
    {
        _files = new InMemoryFileSystem(windows ? PathRules.Windows : PathRules.Linux);
        Write("FOTO.JPG", "f");

        var result = await ScanAsync(Filters(include: ["**/*.jpg"]));

        Assert.Equal(candidates, result.Candidates.Count);
    }

    [Fact]
    public async Task An_excluded_folder_is_not_walked_into_and_the_scan_is_complete()
    {
        Write("src/c.js", "c");
        Write("node_modules/a.js", "a");
        Write("node_modules/lib/b.js", "b");
        await ConfirmAsync("node_modules/a.js", "node_modules/lib/b.js");

        var result = await ScanAsync(Filters(exclude: ["node_modules"]));

        Assert.Equal(["src/c.js"], Paths(result));
        Assert.DoesNotContain(_listed, path => path.Contains("node_modules", StringComparison.Ordinal));
        Assert.True(result.IsComplete);
        Assert.Empty(result.Issues);
        Assert.Equal(
            ["node_modules/a.js", "node_modules/lib/b.js"], result.ForgottenPaths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_file_that_never_stops_changing_is_tried_three_times()
    {
        Write("log.txt", "0");
        _files.Opened = path =>
        {
            _opened.Add(path.Name);
            Write("log.txt", new string('x', _opened.Count + 1));
        };

        var result = await ScanAsync(recordOpens: false);

        Assert.Equal(3, _opened.Count);
        Assert.Equal([new ScanIssue(ClientIssueCodes.FileChanging, "log.txt")], result.Issues);
        Assert.Empty(result.Candidates);
        Assert.Equal(["log.txt"], result.SeenPaths);
    }

    [Fact]
    public async Task A_file_that_changes_once_is_read_again()
    {
        Write("a.txt", "old");
        _files.Opened = path =>
        {
            _opened.Add(path.Name);
            if (_opened.Count == 1)
                Write("a.txt", "new content", Then.AddMinutes(1));
        };

        var result = await ScanAsync(recordOpens: false);

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(Hash("new content"), candidate.Sha256);
        Assert.Equal(11, candidate.Size);
        Assert.Equal(Then.AddMinutes(1), candidate.MTimeUtc);
        Assert.Equal(2, _opened.Count);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_read_leaves_the_scan_incomplete()
    {
        Write("a.txt", "a");
        Write("privada/b.txt", "b");
        _files.DenyRead(At("privada"));

        var result = await ScanAsync();

        Assert.Equal(["a.txt"], Paths(result));
        Assert.Equal([new ScanIssue(ClientIssueCodes.Unreadable, "privada")], result.Issues);
        Assert.Equal(["privada"], result.IncompleteDirectories);
        Assert.False(result.IsComplete);
    }

    [Theory]
    [InlineData("locked", ClientIssueCodes.FileLocked)]
    [InlineData("denied", ClientIssueCodes.Unreadable)]
    public async Task A_file_that_cannot_be_opened_does_not_stop_the_scan(string how, string code)
    {
        Write("a.txt", "a");
        Write("b.txt", "b");
        using var held = how == "locked" ? _files.Lock(At("a.txt")) : null;
        if (how == "denied")
            _files.DenyRead(At("a.txt"));

        var result = await ScanAsync();

        Assert.Equal(["b.txt"], Paths(result));
        Assert.Equal([new ScanIssue(code, "a.txt")], result.Issues);
        Assert.Equal(["a.txt", "b.txt"], result.SeenPaths.Order(StringComparer.Ordinal));
        Assert.True(result.IsComplete);
    }

    [Fact]
    public async Task Links_and_volumes_mounted_inside_are_reported_and_not_followed()
    {
        Write("secret.txt", "s", root: "/srv");
        Write("a.txt", "a");
        _files.AddLink(At("link"), new LocalPath("/srv"));
        _files.Mount(At("mounted"), new VolumeInfo("ext4", "other", false, true));
        Write("mounted/m.txt", "m");
        _index.Add(Entry("link/secret.txt"));

        var result = await ScanAsync();

        Assert.Equal(["a.txt"], Paths(result));
        Assert.Equal(
            [new ScanIssue(ClientIssueCodes.SymlinkSkipped, "link"), new ScanIssue(ClientIssueCodes.SymlinkSkipped, "mounted")],
            result.Issues.OrderBy(i => i.RelativePath, StringComparer.Ordinal));
        Assert.Equal(["link/secret.txt"], result.ForgottenPaths);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public async Task A_cloud_placeholder_is_not_downloaded()
    {
        Write("online.docx", "o");
        _files.SetAttributes(At("online.docx"), FsEntryAttributes.CloudPlaceholder);

        var result = await ScanAsync();

        Assert.Empty(result.Candidates);
        Assert.Empty(_opened);
        Assert.Equal([new ScanIssue(ClientIssueCodes.CloudPlaceholderSkipped, "online.docx")], result.Issues);
        Assert.Equal(["online.docx"], result.SeenPaths);
    }

    // In code, not as theory data: a lone surrogate does not survive the metadata of an attribute.
    [Theory]
    [InlineData(1)]
    [InlineData(0xD800)]
    public async Task A_name_the_protocol_cannot_carry_is_reported(int codeUnit)
    {
        var name = $"bad{(char)codeUnit}name.txt";
        Write(name, "x");

        var result = await ScanAsync();

        Assert.Empty(result.Candidates);
        Assert.Equal([new ScanIssue(ClientIssueCodes.InvalidName, name)], result.Issues);
    }

    // A name that is not valid UTF-8 comes decoded with U+FFFD and leads to no file.
    [Theory]
    [InlineData("gone.txt", null)]
    [InlineData("bad\uFFFD.txt", ClientIssueCodes.InvalidName)]
    public async Task A_listed_file_that_is_not_there_to_be_read(string name, string? code)
    {
        Write(name, "x");
        Write("sub/other.txt", "o");
        _onListing = path =>
        {
            if (path == At("sub"))
                _files.Remove(At(name));
        };

        var result = await ScanAsync();

        Assert.Equal(["sub/other.txt"], Paths(result));
        // One with a problem is still there: it was seen.
        Assert.Equal(code is null ? ["sub/other.txt"] : [name, "sub/other.txt"], result.SeenPaths.Order(StringComparer.Ordinal));
        Assert.Equal(code is null ? [] : [new ScanIssue(code, name)], result.Issues);
    }

    [Fact]
    public async Task A_name_is_measured_and_sent_as_the_protocol_says()
    {
        var long255 = new string('é', 255);
        var decomposed = new string('é', 1).Normalize(NormalizationForm.FormD) + ".txt";
        Write(long255, "l");
        Write(decomposed, "d");
        Write(new string('a', 256), "too long");

        var result = await ScanAsync();

        // Sent as it is on disk; only the measure is taken in NFC.
        Assert.Equal([decomposed, long255], Paths(result));
        Assert.Equal(ClientIssueCodes.InvalidName, Assert.Single(result.Issues).Code);
    }

    [Theory]
    [InlineData(1024, 2, "a/b/c.txt")]
    [InlineData(8, 64, "a/b/c.txt")]
    public async Task A_path_over_the_limits_is_reported(int maxChars, int maxSegments, string tooLong)
    {
        Write("a/b/c.txt", "c");
        Write("a/d.txt", "d");
        await ConfirmAsync("a/b/c.txt");

        var result = await ScanAsync(limits: new ScanLimits(1000, maxChars, maxSegments));

        Assert.Equal(["a/d.txt"], Paths(result));
        Assert.Equal([new ScanIssue(ClientIssueCodes.PathTooLong, tooLong)], result.Issues);
        Assert.Equal(["a/b/c.txt"], result.ForgottenPaths);
    }

    [Fact]
    public async Task A_folder_over_the_limits_is_reported_once_and_not_walked_into()
    {
        Write("a/b/c.txt", "c");
        Write("a/b/d.txt", "d");
        await ConfirmAsync("a/b/c.txt");

        var result = await ScanAsync(limits: new ScanLimits(1000, PathMaxSegments: 1));

        Assert.Equal([new ScanIssue(ClientIssueCodes.PathTooLong, "a/b")], result.Issues);
        Assert.DoesNotContain(_listed, path => path.EndsWith("/a/b", StringComparison.Ordinal));
        Assert.Equal(["a/b/c.txt"], result.ForgottenPaths);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public async Task A_file_over_the_server_limit_is_reported_without_reading_it()
    {
        Write("big.bin", "12345");
        Write("ok.bin", "123");
        await ConfirmAsync("big.bin");

        var result = await ScanAsync(limits: new ScanLimits(3));

        Assert.Equal(["ok.bin"], Paths(result));
        Assert.Equal(["ok.bin"], _opened);
        Assert.Equal([new ScanIssue(ClientIssueCodes.TooLarge, "big.bin")], result.Issues);
        Assert.Equal(["big.bin"], result.ForgottenPaths);
    }

    [Fact]
    public async Task A_file_over_the_filter_size_is_silent()
    {
        Write("big.bin", "12345");
        await ConfirmAsync("big.bin");

        var result = await ScanAsync(Filters(maxSize: 3));

        Assert.Empty(result.Candidates);
        Assert.Empty(result.Issues);
        Assert.Equal(["big.bin"], result.ForgottenPaths);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("link")]
    public async Task A_root_that_cannot_be_walked_is_left_to_the_probe(string how)
    {
        if (how == "link")
            _files.AddLink(new LocalPath(Source), new LocalPath("/srv"));

        var result = await ScanAsync();

        Assert.Empty(result.Candidates);
        Assert.Empty(result.Issues);
        Assert.Empty(result.ForgottenPaths);
        Assert.Equal([""], result.IncompleteDirectories);
    }

    [Fact]
    public async Task A_root_that_cannot_be_listed_is_unreadable()
    {
        Write("a.txt", "a");
        _files.DenyRead(new LocalPath(Source));

        var result = await ScanAsync();

        Assert.Equal([new ScanIssue(ClientIssueCodes.Unreadable, "")], result.Issues);
        Assert.Equal([""], result.IncompleteDirectories);
    }

    [Fact]
    public async Task A_source_that_is_a_file_takes_that_file()
    {
        Write("a.txt", "a");

        var result = await ScanAsync(root: Source + "/a.txt");

        Assert.Equal(["a.txt"], Paths(result));
        Assert.Equal(1, result.EntriesFound);
    }

    [Fact]
    public async Task Every_entry_listed_counts_even_if_filtered()
    {
        Write("a.txt", "a");
        Write("sub/b.txt", "b");

        var result = await ScanAsync(Filters(include: ["*.none"]));

        Assert.Equal(3, result.EntriesFound);
    }

    [Fact]
    public async Task Candidates_keep_their_order_when_several_files_are_hashed_at_once()
    {
        var names = Enumerable.Range(0, 50).Select(i => $"{i:D2}.txt").ToArray();
        foreach (var name in names.Reverse())
            Write(name, name);

        var result = await ScanAsync(options: new ScanOptions { HashParallelism = 4 }, recordOpens: false);

        Assert.Equal(names, Paths(result));
    }

    [Fact]
    public async Task A_cancelled_scan_stops()
    {
        Write("a.txt", "a");
        using var cancellation = new CancellationTokenSource();
        _files.Opened = _ => cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ScanEngine(_files, _environment).ScanAsync(
            new ScanRequest(Job, "Docs", new LocalPath(Source), null, new ScanLimits(1000), _index), cancellation.Token));
    }

    private static AgentFilters Filters(
        string[]? include = null, string[]? exclude = null, long? maxSize = null, bool hidden = false) =>
        new(include ?? [], exclude ?? [], maxSize, hidden);

    private static LocalPath At(string relativePath, string root = Source) =>
        relativePath.Split('/').Aggregate(new LocalPath(root), (path, name) => path.Append(name));

    private void Write(string relativePath, string content, DateTimeOffset? mtime = null, string root = Source)
    {
        _files.WriteFile(At(relativePath, root), Encoding.UTF8.GetBytes(content));
        _files.SetLastWriteTime(At(relativePath, root), mtime ?? Then);
    }

    private Task ConfirmAsync(params string[] relativePaths) => ConfirmInAsync(Source, relativePaths);

    private async Task ConfirmInAsync(string root, params string[] relativePaths)
    {
        foreach (var relativePath in relativePaths)
        {
            var path = At(relativePath, root);
            var entry = (await _files.StatAsync(path, default))!;
            _index.Add(Entry(relativePath) with
            {
                Size = entry.Size,
                MTimeUtc = entry.LastWriteTimeUtc,
                FileIdentity = entry.FileId,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(_files.ReadFile(path)!)),
            });
        }
    }

    private static IndexEntry Entry(string relativePath) => new(
        Job, "Docs", relativePath, 1, Then, new string('a', 64), new FileId("0"), IndexEntryState.Confirmed, "unchanged",
        Guid.Empty, Then);

    private async Task<ScanResult> ScanAsync(
        AgentFilters? filters = null,
        string root = Source,
        ScanLimits? limits = null,
        ScanOptions? options = null,
        bool recordOpens = true)
    {
        if (recordOpens)
            _files.Opened = path => _opened.Add(path.Name);
        _files.Enumerating = path =>
        {
            _listed.Add(path.Value);
            _onListing?.Invoke(path);
        };
        return await new ScanEngine(_files, _environment, options).ScanAsync(
            new ScanRequest(Job, "Docs", new LocalPath(root), filters, limits ?? new ScanLimits(1000), _index), default);
    }

    private static string[] Paths(ScanResult result) => result.Candidates.Select(c => c.RelativePath).ToArray();

    private static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
