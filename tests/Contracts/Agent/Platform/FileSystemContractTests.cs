using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

/// <summary>What the file system suite needs from the world around the port.</summary>
public interface IFileSystemHarness : IAsyncDisposable
{
    IFileSystem FileSystem { get; }

    /// <summary>Empty folder, private to the current user.</summary>
    LocalPath Root { get; }

    /// <summary>Whether <see cref="VolumeInfo.FileIdentityStable"/> must be true in <see cref="Root"/>.</summary>
    bool FileIdentityStable { get; }

    void CreateDirectory(LocalPath path);

    void WriteFile(LocalPath path, byte[] content);

    void Move(LocalPath from, LocalPath to);

    /// <summary>A symbolic link (or, for folders on Windows, a junction).</summary>
    void CreateLink(LocalPath link, LocalPath target);

    /// <summary>Exclusive lock as another process would take it.</summary>
    IDisposable Lock(LocalPath path);

    void MakeWritableByOthers(LocalPath directory);

    /// <summary>
    /// A file whose name the platform cannot decode: not UTF-8 on Linux, an unpaired surrogate on Windows.
    /// </summary>
    void CreateUndecodableFile(LocalPath directory);

    /// <summary>Null if there is no file.</summary>
    byte[]? ReadFile(LocalPath path);
}

public abstract class FileSystemContractTests : ContractSuite<IFileSystemHarness>
{
    private static readonly DateTimeOffset MTime = new(2020, 3, 4, 5, 6, 7, TimeSpan.Zero);

    private IFileSystem Fs => Harness.FileSystem;

    private LocalPath At(params string[] names) => names.Aggregate(Harness.Root, (path, name) => path.Append(name));

    private void Write(LocalPath path, string text) => Harness.WriteFile(path, Encoding.UTF8.GetBytes(text));

    private string? Read(LocalPath path) => Harness.ReadFile(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private async Task<List<FsEntry>> List(LocalPath directory)
    {
        var entries = new List<FsEntry>();
        await foreach (var entry in Fs.EnumerateAsync(directory, Ct))
            entries.Add(entry);
        return entries.OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    private async Task<string> WriteTemp(DirectoryHandle dir, string text, string name, bool replace)
    {
        await using var temp = await Fs.CreateTempAsync(dir, Ct);
        await temp.Content.WriteAsync(Encoding.UTF8.GetBytes(text), Ct);
        await Fs.CommitTempAsync(temp, dir, name, replace, MTime, Ct);
        return temp.TempName;
    }

    [Fact]
    public async Task Enumerate_lists_direct_children_with_type_size_and_identity()
    {
        Harness.CreateDirectory(At("sub"));
        Write(At("a.txt"), "abc");
        Write(At("sub", "deep.txt"), "x");

        var entries = await List(Harness.Root);

        Assert.Equal(["a.txt", "sub"], entries.Select(e => e.Name));
        Assert.Equal([FsEntryType.File, FsEntryType.Directory], entries.Select(e => e.Type));
        Assert.Equal(3, entries[0].Size);
        Assert.Equal(At("a.txt"), entries[0].Path);
        Assert.NotNull(entries[0].FileId);
        Assert.Equal(TimeSpan.Zero, entries[0].LastWriteTimeUtc.Offset);
    }

    [Fact]
    public async Task An_undecodable_name_is_listed_with_its_mark_and_an_ordinary_one_without_it()
    {
        Write(At("a\u00f1o.txt"), "x");
        Harness.CreateUndecodableFile(Harness.Root);

        var entries = await List(Harness.Root);

        Assert.Equal(2, entries.Count);
        var ordinary = Assert.Single(entries, e => e.Name == "a\u00f1o.txt");
        Assert.False(ordinary.Attributes.HasFlag(FsEntryAttributes.UndecodableName));
        Assert.True(Assert.Single(entries, e => e != ordinary).Attributes.HasFlag(FsEntryAttributes.UndecodableName));
    }

    [Fact]
    public async Task A_link_is_reported_as_a_link_and_its_target_is_not_listed()
    {
        Harness.CreateDirectory(At("source"));
        Harness.CreateDirectory(At("other"));
        Write(At("other", "secret.txt"), "s");
        Harness.CreateLink(At("source", "shortcut"), At("other"));

        var entry = Assert.Single(await List(At("source")));

        Assert.Equal(("shortcut", FsEntryType.Link), (entry.Name, entry.Type));
        Assert.Equal(FsEntryType.Link, (await Fs.StatAsync(At("source", "shortcut"), Ct))?.Type);
        var error = await Assert.ThrowsAsync<UnsafePathException>(() => List(At("source", "shortcut")));
        Assert.Equal(UnsafePathReason.Link, error.Reason);
    }

    [Fact]
    public async Task A_file_link_is_not_opened()
    {
        Write(At("target.txt"), "t");
        Harness.CreateLink(At("link.txt"), At("target.txt"));

        var error = await Assert.ThrowsAsync<UnsafePathException>(() => Fs.OpenReadAsync(At("link.txt"), Ct));

        Assert.Equal(UnsafePathReason.Link, error.Reason);
    }

    [Fact]
    public async Task Stat_of_a_missing_path_is_null()
    {
        Assert.Null(await Fs.StatAsync(At("missing"), Ct));
        Assert.Null(await Fs.StatAsync(At("missing", "child"), Ct));
    }

    [Fact]
    public async Task Listing_a_missing_folder_fails_instead_of_looking_empty() =>
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => List(At("missing")));

    [Fact]
    public async Task File_identity_is_per_file_and_survives_a_rename()
    {
        Write(At("a"), "1");
        Write(At("b"), "1");
        var a = (await Fs.StatAsync(At("a"), Ct))?.FileId;
        var b = (await Fs.StatAsync(At("b"), Ct))?.FileId;
        Assert.NotNull(a);
        Assert.NotEqual(a, b);

        Harness.Move(At("a"), At("c"));

        Assert.Equal(a, (await Fs.StatAsync(At("c"), Ct))?.FileId);
    }

    [Fact]
    public async Task Probe_gives_the_same_root_identity_twice_and_another_for_another_root()
    {
        Harness.CreateDirectory(At("one"));
        Harness.CreateDirectory(At("two"));

        var first = await Fs.ProbeSourceRootAsync(At("one"), Ct);
        var again = await Fs.ProbeSourceRootAsync(At("one"), Ct);
        var other = await Fs.ProbeSourceRootAsync(At("two"), Ct);

        Assert.True(first.Exists);
        Assert.Equal(FsEntryType.Directory, first.Type);
        Assert.False(first.IsEmptyMountPoint);
        Assert.NotNull(first.Identity);
        Assert.Equal(first.Identity, again.Identity);
        Assert.NotEqual(first.Identity, other.Identity);
        Assert.Equal(first.Volume?.VolumeId, first.Identity.VolumeId);
    }

    [Fact]
    public async Task Probe_accepts_a_single_file_as_source_root()
    {
        Write(At("one.txt"), "1");

        var probe = await Fs.ProbeSourceRootAsync(At("one.txt"), Ct);

        Assert.Equal((true, (FsEntryType?)FsEntryType.File), (probe.Exists, probe.Type));
    }

    [Fact]
    public async Task Probe_of_a_missing_root_has_no_identity()
    {
        var probe = await Fs.ProbeSourceRootAsync(At("missing"), Ct);

        Assert.False(probe.Exists);
        Assert.Null(probe.Identity);
        Assert.Null(probe.Type);
    }

    [Fact]
    public async Task Volume_info_identifies_the_volume_and_whether_file_identity_is_stable()
    {
        var volume = await Fs.GetVolumeInfoAsync(Harness.Root, Ct);

        Assert.NotEmpty(volume.FileSystemType);
        Assert.NotEmpty(volume.VolumeId);
        Assert.False(volume.IsNetwork);
        Assert.Equal(Harness.FileIdentityStable, volume.FileIdentityStable);
    }

    [Fact]
    public async Task Open_read_returns_the_content_and_allows_other_readers()
    {
        Write(At("a.txt"), "hello");

        await using var one = await Fs.OpenReadAsync(At("a.txt"), Ct);
        await using var two = await Fs.OpenReadAsync(At("a.txt"), Ct);

        Assert.Equal("hello", await new StreamReader(one.Content).ReadToEndAsync());
        Assert.Equal("hello", await new StreamReader(two.Content).ReadToEndAsync());
    }

    [Fact]
    public async Task Reading_a_locked_file_throws_FileLockedException()
    {
        Write(At("a.txt"), "a");
        using var _ = Harness.Lock(At("a.txt"));

        await Assert.ThrowsAsync<FileLockedException>(() => Fs.OpenReadAsync(At("a.txt"), Ct));
    }

    [Fact]
    public async Task A_destination_writable_by_others_is_rejected()
    {
        Harness.CreateDirectory(At("open"));
        Harness.MakeWritableByOthers(At("open"));

        var error = await Assert.ThrowsAsync<UnsafePathException>(() => Fs.OpenDestinationRootAsync(At("open"), Ct));

        Assert.Equal(UnsafePathReason.WritableByOthers, error.Reason);
    }

    [Fact]
    public async Task A_destination_that_is_a_link_is_rejected()
    {
        Harness.CreateDirectory(At("real"));
        Harness.CreateLink(At("link"), At("real"));

        var error = await Assert.ThrowsAsync<UnsafePathException>(() => Fs.OpenDestinationRootAsync(At("link"), Ct));

        Assert.Equal(UnsafePathReason.Link, error.Reason);
    }

    [Fact]
    public async Task A_child_folder_that_is_a_link_is_not_followed()
    {
        Harness.CreateDirectory(At("dest"));
        Harness.CreateDirectory(At("outside"));
        Harness.CreateLink(At("dest", "Docs"), At("outside"));
        await using var root = await Fs.OpenDestinationRootAsync(At("dest"), Ct);

        var error = await Assert.ThrowsAsync<UnsafePathException>(() => Fs.OpenOrCreateChildDirectoryAsync(root, "Docs", Ct));

        Assert.Equal(UnsafePathReason.Link, error.Reason);
        Assert.Empty(await List(At("outside")));
    }

    [Fact]
    public async Task A_child_folder_that_is_a_file_is_rejected()
    {
        Write(At("Docs"), "d");
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);

        var error = await Assert.ThrowsAsync<UnsafePathException>(() => Fs.OpenOrCreateChildDirectoryAsync(root, "Docs", Ct));

        Assert.Equal(UnsafePathReason.NotADirectory, error.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    public async Task Names_that_are_not_a_single_segment_are_rejected(string name)
    {
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);
        await using var temp = await Fs.CreateTempAsync(root, Ct);

        Assert.False(Fs.Rules.IsValidName(name));
        await Assert.ThrowsAsync<ArgumentException>(() => Fs.OpenOrCreateChildDirectoryAsync(root, name, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => Fs.CommitTempAsync(temp, root, name, true, MTime, Ct));
    }

    [Fact]
    public async Task A_temporary_is_moved_into_place_with_its_mtime()
    {
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);
        await using var docs = await Fs.OpenOrCreateChildDirectoryAsync(root, "Docs", Ct);

        var tempName = await WriteTemp(docs, "content", "a.txt", replace: false);

        Assert.Matches(@"^\.dc-restore-[^/\\]+\.tmp$", tempName);
        Assert.Equal("content", Read(At("Docs", "a.txt")));
        Assert.Equal(MTime, (await Fs.StatAsync(At("Docs", "a.txt"), Ct))?.LastWriteTimeUtc);
        Assert.Equal(["a.txt"], (await List(At("Docs"))).Select(e => e.Name));
    }

    [Fact]
    public async Task Two_temporaries_in_a_folder_are_different_files()
    {
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);
        await using var one = await Fs.CreateTempAsync(root, Ct);
        await using var two = await Fs.CreateTempAsync(root, Ct);

        Assert.NotEqual(one.TempName, two.TempName);
        Assert.Equal(2, (await List(Harness.Root)).Count);
    }

    [Fact]
    public async Task A_temporary_that_is_not_committed_disappears()
    {
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);
        await using (var temp = await Fs.CreateTempAsync(root, Ct))
            Assert.Single(await List(Harness.Root));

        Assert.Empty(await List(Harness.Root));
    }

    [Fact]
    public async Task Commit_does_not_overwrite_unless_asked()
    {
        Write(At("a.txt"), "old");
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);

        await Assert.ThrowsAnyAsync<IOException>(() => WriteTemp(root, "new", "a.txt", replace: false));
        Assert.Equal("old", Read(At("a.txt")));
        Assert.Single(await List(Harness.Root));

        await WriteTemp(root, "new", "a.txt", replace: true);
        Assert.Equal("new", Read(At("a.txt")));
    }

    [Fact]
    public async Task Replacing_a_link_leaves_its_target_untouched()
    {
        Harness.CreateDirectory(At("dest"));
        Write(At("outside.txt"), "keep");
        Harness.CreateLink(At("dest", "a.txt"), At("outside.txt"));
        await using var root = await Fs.OpenDestinationRootAsync(At("dest"), Ct);

        await WriteTemp(root, "new", "a.txt", replace: true);

        Assert.Equal("keep", Read(At("outside.txt")));
        Assert.Equal(FsEntryType.File, (await Fs.StatAsync(At("dest", "a.txt"), Ct))?.Type);
        Assert.Equal("new", Read(At("dest", "a.txt")));
    }

    [Fact]
    public async Task A_handle_keeps_pointing_to_its_folder_when_the_path_is_swapped_for_a_link()
    {
        Harness.CreateDirectory(At("dest"));
        Harness.CreateDirectory(At("outside"));
        await using var root = await Fs.OpenDestinationRootAsync(At("dest"), Ct);
        Harness.Move(At("dest"), At("moved"));
        Harness.CreateLink(At("dest"), At("outside"));

        await WriteTemp(root, "new", "a.txt", replace: false);

        Assert.Empty(await List(At("outside")));
        Assert.Equal("new", Read(At("moved", "a.txt")));
    }

    [Fact]
    public async Task Stat_and_read_of_a_child_of_an_open_folder_do_not_follow_links()
    {
        Write(At("a.txt"), "abc");
        Write(At("target.txt"), "secret");
        Harness.CreateLink(At("link"), At("target.txt"));
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);

        var file = await Fs.StatAsync(root, "a.txt", Ct);
        await using var content = await Fs.OpenReadAsync(root, "a.txt", Ct);

        Assert.NotNull(file);
        Assert.Equal((FsEntryType.File, 3L, At("a.txt")), (file.Type, file.Size, file.Path));
        Assert.Equal((await Fs.StatAsync(At("a.txt"), Ct))!.FileId, file.FileId);
        Assert.Equal("abc", await new StreamReader(content.Content).ReadToEndAsync(Ct));
        Assert.Null(await Fs.StatAsync(root, "missing", Ct));
    }

    [Fact]
    public async Task A_child_that_is_a_link_is_seen_as_a_link_and_not_read()
    {
        Harness.CreateDirectory(At("other"));
        Harness.CreateLink(At("link"), At("other"));
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);

        var link = await Fs.StatAsync(root, "link", Ct);
        Assert.NotNull(link);
        Assert.Equal(FsEntryType.Link, link.Type);
        await Assert.ThrowsAsync<UnsafePathException>(() => Fs.OpenReadAsync(root, "link", Ct));
    }

    [Fact]
    public async Task Rename_never_replaces()
    {
        Write(At("a.txt"), "a");
        Write(At("b.txt"), "b");
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);

        await Assert.ThrowsAnyAsync<IOException>(() => Fs.RenameAsync(root, "a.txt", "b.txt", Ct));
        await Fs.RenameAsync(root, "a.txt", "c.txt", Ct);

        Assert.Equal((null, "b", "a"), (Read(At("a.txt")), Read(At("b.txt")), Read(At("c.txt"))));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Fs.RenameAsync(root, "a.txt", "d.txt", Ct));
    }

    [Fact]
    public async Task Delete_removes_a_file_or_a_link_and_not_what_the_link_points_to()
    {
        Write(At("a.txt"), "a");
        Write(At("target.txt"), "kept");
        Harness.CreateLink(At("link"), At("target.txt"));
        await using var root = await Fs.OpenDestinationRootAsync(Harness.Root, Ct);

        await Fs.DeleteFileAsync(root, "a.txt", Ct);
        await Fs.DeleteFileAsync(root, "link", Ct);
        await Fs.DeleteFileAsync(root, "missing", Ct);

        Assert.Equal(["target.txt"], (await List(Harness.Root)).Select(e => e.Name));
        Assert.Equal("kept", Read(At("target.txt")));
    }
}
