using System.Runtime.Versioning;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Linux;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>The FreeDesktop trash over real folders and mounts (agente-pc.md 9).</summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxTrashTests : IDisposable
{
    private const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly string _work = Directory.CreateTempSubdirectory("dc-trash-").FullName;
    private readonly List<string> _mounted = [];
    private readonly string _home;
    private readonly Clock _clock = new();
    private readonly LinuxTrashBin _trash;

    public LinuxTrashTests()
    {
        _home = Folder("home");
        _trash = new LinuxTrashBin(new() { Home = _home, Variable = _ => null, Time = _clock });
    }

    public void Dispose()
    {
        foreach (var mounted in Enumerable.Reverse(_mounted))
            Shell.Run("umount", mounted);
        Directory.Delete(_work, recursive: true);
    }

    private static uint Uid => uint.Parse(Shell.Run("id", "-u").Output);

    private string HomeTrash => Path.Combine(_home, ".local/share/Trash");

    [Fact]
    public async Task A_file_of_the_home_disk_goes_to_the_home_trash_with_its_info()
    {
        var file = Write("home/docs/año 100%.txt", "old");

        Assert.Equal(TrashResult.Moved, await Move(file));

        Assert.False(File.Exists(file));
        Assert.Equal("old", File.ReadAllText(Path.Combine(HomeTrash, "files/año 100%.txt")));
        Assert.Equal(
            $"[Trash Info]\nPath={_home}/docs/a%C3%B1o%20100%25.txt\nDeletionDate=2026-03-10T12:30:05\n",
            File.ReadAllText(Path.Combine(HomeTrash, "info/año 100%.txt.trashinfo")));
        Assert.Equal(Owner, File.GetUnixFileMode(HomeTrash));
    }

    [Fact]
    public async Task The_folders_the_user_already_had_keep_their_permissions()
    {
        var share = Folder("home/.local/share");
        var mode = File.GetUnixFileMode(share) | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        File.SetUnixFileMode(share, mode);

        Assert.Equal(TrashResult.Moved, await Move(Write("a.txt", "x")));

        Assert.Equal(mode, File.GetUnixFileMode(share));
    }

    [Fact]
    public async Task XDG_DATA_HOME_moves_the_home_trash()
    {
        var data = Path.Combine(_work, "data");
        var trash = new LinuxTrashBin(new() { Home = _home, Variable = name => name == "XDG_DATA_HOME" ? data : null });

        Assert.Equal(TrashResult.Moved, await trash.MoveToTrashAsync(new(Write("a.txt", "x")), CancellationToken.None));

        Assert.True(File.Exists(Path.Combine(data, "Trash/files/a.txt")));
    }

    [Fact]
    public async Task Nothing_already_in_the_trash_is_overwritten()
    {
        Assert.Equal(TrashResult.Moved, await Move(Write("one/a.txt", "1")));
        Assert.Equal(TrashResult.Moved, await Move(Write("two/a.txt", "2")));
        // A file without info, left by someone else.
        File.WriteAllText(Path.Combine(HomeTrash, "files/a.3.txt"), "stray");
        Assert.Equal(TrashResult.Moved, await Move(Write("three/a.txt", "3")));

        Assert.Equal(
            ["a.2.txt=2", "a.3.txt=stray", "a.4.txt=3", "a.txt=1"],
            Directory.GetFiles(Path.Combine(HomeTrash, "files"))
                .Select(f => $"{Path.GetFileName(f)}={File.ReadAllText(f)}").Order(StringComparer.Ordinal));
        Assert.Equal(
            ["a.2.txt.trashinfo", "a.4.txt.trashinfo", "a.txt.trashinfo"],
            Directory.GetFiles(Path.Combine(HomeTrash, "info")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_name_as_long_as_the_disk_allows_still_goes_to_the_trash()
    {
        var name = new string('ñ', 125) + ".txt";

        Assert.Equal(TrashResult.Moved, await Move(Write("one/" + name, "1")));
        Assert.Equal(TrashResult.Moved, await Move(Write("two/" + name, "2")));

        var files = Directory.GetFiles(Path.Combine(HomeTrash, "files"));
        Assert.Equal(2, files.Length);
        Assert.All(files, f => Assert.True(Encoding.UTF8.GetByteCount(Path.GetFileName(f) + ".trashinfo") <= 255));
    }

    [Fact]
    public async Task A_link_goes_to_the_trash_and_its_target_stays()
    {
        var target = Write("target.txt", "kept");
        var link = Path.Combine(_work, "link.txt");
        File.CreateSymbolicLink(link, target);

        Assert.Equal(TrashResult.Moved, await Move(link));

        Assert.Equal("kept", File.ReadAllText(target));
        Assert.Null(new FileInfo(link).LinkTarget);
        Assert.Equal(target, new FileInfo(Path.Combine(HomeTrash, "files/link.txt")).LinkTarget);
    }

    [Fact]
    public async Task A_folder_is_not_moved_and_nothing_is_an_error()
    {
        Assert.Equal(TrashResult.NotAvailable, await Move(Folder("docs")));
        Assert.True(Directory.Exists(Path.Combine(_work, "docs")));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Move(Path.Combine(_work, "nothing")));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Move(Path.Combine(_work, "nothing", "a")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("files")]
    [InlineData("info")]
    public async Task A_trash_that_is_a_link_is_not_used(string part)
    {
        var elsewhere = Folder("elsewhere");
        var link = Path.Combine(HomeTrash, part).TrimEnd('/');
        Directory.CreateDirectory(Path.GetDirectoryName(link)!, Owner);
        Directory.CreateSymbolicLink(link, elsewhere);

        await AssertStays(Write("a.txt", "x"));
        Assert.Empty(Directory.GetFiles(elsewhere, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("")]
    [InlineData("files")]
    [InlineData("info")]
    public async Task A_trash_that_others_can_write_is_not_used(string part)
    {
        var folder = Directory.CreateDirectory(Path.Combine(HomeTrash, part)).FullName;
        File.SetUnixFileMode(folder, Owner | UnixFileMode.OtherWrite);

        await AssertStays(Write("a.txt", "x"));
    }

    [MountFact]
    public async Task A_trash_of_another_user_is_not_used()
    {
        var disk = Mount("disk");
        var trash = Directory.CreateDirectory(Path.Combine(disk, $".Trash-{Uid}"), Owner).FullName;
        Assert.Equal(0, Shell.Run("chown", "12345", trash).Code);

        await AssertStays(Write("disk/a.txt", "x"));
        Assert.Empty(Directory.GetFileSystemEntries(trash));
    }

    [MountFact]
    public async Task A_file_of_another_disk_goes_to_the_trash_of_that_disk_with_a_relative_path()
    {
        var disk = Mount("disk");
        var file = Write("disk/docs/a b.txt", "old");

        Assert.Equal(TrashResult.Moved, await Move(file));

        var trash = Path.Combine(disk, $".Trash-{Uid}");
        Assert.Equal(Owner, File.GetUnixFileMode(trash));
        Assert.Equal("old", File.ReadAllText(Path.Combine(trash, "files/a b.txt")));
        Assert.Equal(
            "[Trash Info]\nPath=docs/a%20b.txt\nDeletionDate=2026-03-10T12:30:05\n",
            File.ReadAllText(Path.Combine(trash, "info/a b.txt.trashinfo")));
        Assert.False(Directory.Exists(HomeTrash));
    }

    [MountFact]
    public async Task The_shared_trash_of_a_disk_is_used_only_with_the_sticky_bit()
    {
        var disk = Mount("disk");
        var shared = Directory.CreateDirectory(Path.Combine(disk, ".Trash")).FullName;

        Assert.Equal(TrashResult.Moved, await Move(Write("disk/a.txt", "1")));
        Assert.True(File.Exists(Path.Combine(disk, $".Trash-{Uid}/files/a.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(shared));

        Assert.Equal(0, Shell.Run("chmod", "1777", shared).Code);
        Assert.Equal(TrashResult.Moved, await Move(Write("disk/b.txt", "2")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(shared, $"{Uid}/files/b.txt")));
        Assert.Contains("Path=b.txt\n", File.ReadAllText(Path.Combine(shared, $"{Uid}/info/b.txt.trashinfo")));
    }

    [MountFact]
    public async Task A_shared_trash_that_is_a_link_is_not_used()
    {
        var disk = Mount("disk");
        var elsewhere = Directory.CreateDirectory(Path.Combine(disk, "elsewhere")).FullName;
        Assert.Equal(0, Shell.Run("chmod", "1777", elsewhere).Code);
        Directory.CreateSymbolicLink(Path.Combine(disk, ".Trash"), elsewhere);

        Assert.Equal(TrashResult.Moved, await Move(Write("disk/a.txt", "1")));

        Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        Assert.True(File.Exists(Path.Combine(disk, $".Trash-{Uid}/files/a.txt")));
    }

    [MountFact]
    public async Task Where_the_trash_of_a_disk_cannot_be_created_the_file_stays_and_can_be_renamed()
    {
        var disk = Mount("disk");
        var file = Write("disk/docs/a.txt", "old");
        // Root ignores permissions: only an immutable folder refuses it.
        Assert.Equal(0, Shell.Run("chattr", "+i", disk).Code);
        try
        {
            await AssertStays(file);
            File.Move(file, file + ".dc-replaced-20260310-123005");
        }
        finally
        {
            Shell.Run("chattr", "-i", disk);
        }
    }

    [MountFact]
    public async Task A_move_that_fails_leaves_the_file_and_no_info()
    {
        var disk = Mount("disk");
        var file = Write("disk/docs/a.txt", "old");
        Assert.Equal(0, Shell.Run("chattr", "+i", file).Code);
        try
        {
            await AssertStays(file);
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(disk, $".Trash-{Uid}/info")));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(disk, $".Trash-{Uid}/files")));
        }
        finally
        {
            Shell.Run("chattr", "-i", file);
        }
    }

    private async Task AssertStays(string file)
    {
        var content = File.ReadAllText(file);
        Assert.Equal(TrashResult.NotAvailable, await Move(file));
        Assert.Equal(content, File.ReadAllText(file));
    }

    private Task<TrashResult> Move(string path) => _trash.MoveToTrashAsync(new LocalPath(path), CancellationToken.None);

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_work, name)).FullName;

    private string Write(string name, string content)
    {
        var path = Path.Combine(_work, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string Mount(string name)
    {
        var image = Path.Combine(_work, name + ".img");
        using (var file = File.Create(image))
            file.SetLength(8 * 1024 * 1024);
        var point = Folder(name);
        Assert.Equal(0, Shell.Run("mkfs.ext4", "-q", "-F", image).Code);
        Assert.Equal(0, Shell.Run("mount", "-o", "loop", image, point).Code);
        _mounted.Add(point);
        return point;
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 3, 10, 10, 30, 5, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone { get; } =
            TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(2), "test", "test");
    }
}
