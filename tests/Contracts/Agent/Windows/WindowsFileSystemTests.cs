using System.Runtime.Versioning;
using System.Security.Principal;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Windows;

namespace DeviceCloud.Contract.Tests.Agent.Windows;

/// <summary>The scenarios of issue 0194 that only make sense on Windows.</summary>
[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsFileSystemTests : IDisposable
{
    private readonly WindowsSandbox _sandbox = new();
    private readonly WindowsFileSystem _files = new();

    private static CancellationToken Ct => CancellationToken.None;

    public void Dispose() => _sandbox.Dispose();

    private LocalPath At(params string[] segments) =>
        new(WindowsPaths.Normalize(Path.Combine([_sandbox.Work, .. segments])));

    private async Task<List<FsEntry>> List(LocalPath folder)
    {
        var entries = new List<FsEntry>();
        await foreach (var entry in _files.EnumerateAsync(folder, Ct))
            entries.Add(entry);
        return entries;
    }

    [Fact]
    public async Task A_path_over_260_characters_is_listed_and_read_whole()
    {
        var folder = At(new string('a', 100), new string('b', 100), new string('c', 100));
        Directory.CreateDirectory(folder.Value);
        File.WriteAllText(folder.Append("deep.txt").Value, "deep");

        var entry = Assert.Single(await List(folder));

        Assert.True(entry.Path.Value.Length > 260, entry.Path.Value);
        Assert.Equal(
            $"{new string('a', 100)}/{new string('b', 100)}/{new string('c', 100)}/deep.txt",
            WindowsPaths.Relative(At(), entry.Path));
        await using var read = await _files.OpenReadAsync(entry.Path, Ct);
        Assert.Equal("deep", await new StreamReader(read.Content).ReadToEndAsync());
    }

    [Fact]
    public async Task A_junction_to_the_system_folder_is_a_link_and_is_not_listed()
    {
        WindowsSandbox.Junction(At("win").Value, Environment.GetFolderPath(Environment.SpecialFolder.Windows));

        var entry = Assert.Single(await List(At()));

        Assert.Equal((FsEntryType.Link, "win"), (entry.Type, entry.Name));
        var error = await Assert.ThrowsAsync<UnsafePathException>(() => List(At("win")));
        Assert.Equal(UnsafePathReason.Link, error.Reason);
    }

    // RecallOnDataAccess is set by cloud filter drivers only; Offline is the placeholder bit that a program can set.
    [Fact]
    public async Task An_offline_file_is_a_cloud_placeholder()
    {
        File.WriteAllText(At("cloud.txt").Value, "x");
        File.SetAttributes(At("cloud.txt").Value, FileAttributes.Offline);

        var entry = Assert.Single(await List(At()));

        Assert.True(entry.Attributes.HasFlag(FsEntryAttributes.CloudPlaceholder), entry.Attributes.ToString());
    }

    [Theory]
    [InlineData(@"\\servidor\recurso\docs")]
    [InlineData(@"\\localhost\no-such-share")]
    public async Task A_unc_root_is_a_network_root(string path)
    {
        var probe = await _files.ProbeSourceRootAsync(new LocalPath(path), Ct);

        Assert.Equal((true, (bool?)true), (probe.Exists, probe.Volume?.IsNetwork));
    }

    [Fact]
    public async Task A_network_drive_letter_is_a_network_root()
    {
        var drive = "DEFGHIJKLMNOPQRSTUVWXYZ".Reverse().First(c => !Directory.Exists($@"{c}:\"));
        var system = Path.GetPathRoot(_sandbox.Work)![0];
        WindowsSandbox.Run("net.exe", "use", $"{drive}:", $@"\\localhost\{system}$", "/persistent:no");
        try
        {
            var probe = await _files.ProbeSourceRootAsync(new LocalPath($@"{drive}:\"), Ct);

            Assert.Equal((true, (bool?)true), (probe.Exists, probe.Volume?.IsNetwork));
        }
        finally
        {
            WindowsSandbox.Run("net.exe", "use", $"{drive}:", "/delete", "/y");
        }
    }

    [Fact]
    public async Task A_drive_that_does_not_exist_is_not_found()
    {
        var drive = "DEFGHIJKLMNOPQRSTUVWXYZ".Reverse().First(c => !Directory.Exists($@"{c}:\"));

        var probe = await _files.ProbeSourceRootAsync(new LocalPath($@"{drive}:\docs"), Ct);

        Assert.False(probe.Exists);
    }

    [Fact]
    public async Task The_root_identity_holds_the_volume_guid_and_serial()
    {
        var probe = await _files.ProbeSourceRootAsync(At(), Ct);

        Assert.Matches(@"^\{[0-9a-fA-F-]{36}\}/[0-9A-F]{8}$", probe.Identity!.VolumeId);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_read_fails_alone()
    {
        Directory.CreateDirectory(At("closed").Value);
        File.WriteAllText(At("open.txt").Value, "x");
        var me = "*" + WindowsIdentity.GetCurrent().User!.Value;
        WindowsSandbox.Run("icacls.exe", At("closed").Value, "/deny", $"{me}:(RD)");
        try
        {
            Assert.Equal(["closed", "open.txt"], (await List(At())).Select(e => e.Name).Order(StringComparer.Ordinal));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => List(At("closed")));
        }
        finally
        {
            WindowsSandbox.Run("icacls.exe", At("closed").Value, "/remove:d", me);
        }
    }

    [Fact(Skip = "Needs a second volume mounted on the same letter (VHD); the identity format is covered above.")]
    public void Another_disk_with_the_same_letter_has_another_identity()
    {
    }
}
