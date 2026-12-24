using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Contract.Tests.Agent.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Linux;

[SupportedOSPlatform("linux")]
public sealed class LinuxLogFolderContractTests : LogFolderContractTests
{
    protected override Task<ILogFolderHarness> CreateHarnessAsync() => Task.FromResult<ILogFolderHarness>(new Harness_());

    [Fact]
    public void The_folder_is_0700_and_the_file_0600()
    {
        Harness.Open().Append("agent-20260101.log", [1]);
        var harness = (Harness_)Harness;

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(harness.Folder));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(Path.Combine(harness.Folder, "agent-20260101.log")));
    }

    [Fact]
    public void A_link_in_place_of_the_folder_is_not_followed()
    {
        var harness = (Harness_)Harness;
        var target = Directory.CreateDirectory(Path.Combine(harness.Work, "target")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(harness.Folder)!);
        Directory.CreateSymbolicLink(harness.Folder, target);

        Assert.ThrowsAny<Exception>(() => Harness.Open().Append("agent-20260101.log", [1]));

        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    private sealed class Harness_ : ILogFolderHarness
    {
        private readonly LinuxSandbox _sandbox = new();

        public string Work => _sandbox.Work;

        public string Folder => Path.Combine(Work, "state", "logs");

        private string VictimPath => Path.Combine(Work, "victim");

        public ILogFolder Open() => new LinuxLogFolder(new LocalPath(Folder));

        public string? Read(string name) => File.Exists(Path.Combine(Folder, name)) ? File.ReadAllText(Path.Combine(Folder, name)) : null;

        public void DeleteFolder() => Directory.Delete(Folder, recursive: true);

        public void PlantLink(string name)
        {
            File.WriteAllText(VictimPath, "untouched");
            File.CreateSymbolicLink(Path.Combine(Folder, name), VictimPath);
        }

        public string Victim() => File.ReadAllText(VictimPath);

        public bool IsPrivate(string name) =>
            (File.GetUnixFileMode(Folder) & (UnixFileMode)0b000_111_111) == 0
            && (File.GetUnixFileMode(Path.Combine(Folder, name)) & (UnixFileMode)0b000_111_111) == 0;

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
