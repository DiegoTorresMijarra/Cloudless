using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Contract.Tests.Agent.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Linux;

// The Linux adapters pass the suites of the ports (ADR-0017). They need Linux; the Windows job filters by category.
[SupportedOSPlatform("linux")]
public sealed class LinuxFileSystemContractTests : FileSystemContractTests
{
    protected override Task<IFileSystemHarness> CreateHarnessAsync() => Task.FromResult<IFileSystemHarness>(new Harness_());

    private sealed class Harness_ : IFileSystemHarness
    {
        private const UnixFileMode Folder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        private readonly LinuxSandbox _sandbox = new();

        public Harness_()
        {
            Root = new LocalPath(Path.Combine(_sandbox.Work, "root"));
            CreateDirectory(Root);
            FileSystem = new LinuxFileSystem(new LinuxFileSystemOptions { ByUuidPath = _sandbox.ByUuid });
        }

        public IFileSystem FileSystem { get; }

        public LocalPath Root { get; }

        public bool FileIdentityStable => true;

        public void CreateDirectory(LocalPath path) => Directory.CreateDirectory(path.Value, Folder);

        public void WriteFile(LocalPath path, byte[] content) => File.WriteAllBytes(path.Value, content);

        public void Move(LocalPath from, LocalPath to)
        {
            if (Directory.Exists(from.Value))
                Directory.Move(from.Value, to.Value);
            else
                File.Move(from.Value, to.Value);
        }

        public void CreateLink(LocalPath link, LocalPath target) => File.CreateSymbolicLink(link.Value, target.Value);

        public IDisposable Lock(LocalPath path) => new FileStream(path.Value, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        public void MakeWritableByOthers(LocalPath directory) =>
            File.SetUnixFileMode(directory.Value, Folder | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);

        // .NET strings cannot hold the name, so the shell creates it from its bytes.
        public void CreateUndecodableFile(LocalPath directory) =>
            LinuxSandbox.Shell("sh", "-c", "printf x > \"$1/$(printf 'bad\\377.txt')\"", "sh", directory.Value);

        public byte[]? ReadFile(LocalPath path) => File.Exists(path.Value) ? File.ReadAllBytes(path.Value) : null;

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

[SupportedOSPlatform("linux")]
public sealed class LinuxChangeWatcherContractTests : ChangeWatcherContractTests
{
    protected override Task<IChangeWatcherHarness> CreateHarnessAsync() =>
        Task.FromResult<IChangeWatcherHarness>(new Harness_());

    private sealed class Harness_ : IChangeWatcherHarness
    {
        private readonly LinuxSandbox _sandbox = new();
        private readonly LinuxChangeWatcher _watcher = new();

        public Harness_() => Root = new LocalPath(_sandbox.Work);

        public IChangeWatcher Watcher => _watcher;

        public LocalPath Root { get; }

        public void CreateDirectory(LocalPath path) => Directory.CreateDirectory(path.Value);

        public void WriteFile(LocalPath path, byte[] content) => File.WriteAllBytes(path.Value, content);

        public void DeleteFile(LocalPath path) => File.Delete(path.Value);

        public void MoveDirectory(LocalPath from, LocalPath to) => Directory.Move(from.Value, to.Value);

        public void ChangeAttributes(LocalPath file) =>
            File.SetUnixFileMode(file.Value, UnixFileMode.UserRead);

        public void Overflow() => _watcher.Fail(new InternalBufferOverflowException());

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

[SupportedOSPlatform("linux")]
public sealed class LinuxCredentialStoreContractTests : CredentialStoreContractTests
{
    protected override Task<ICredentialStoreHarness> CreateHarnessAsync() =>
        Task.FromResult<ICredentialStoreHarness>(new Harness_());

    private sealed class Harness_ : ICredentialStoreHarness
    {
        private readonly LinuxSandbox _sandbox = new();
        private readonly LocalPath _folder;

        public Harness_() => _folder = new LocalPath(Path.Combine(_sandbox.Work, "config", "devicecloud-agent"));

        public ICredentialStore OpenStore() => new LinuxCredentialStore(_folder);

        public void MakeReadableByOthers() => File.SetUnixFileMode(
            _folder.Value,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

[SupportedOSPlatform("linux")]
public sealed class LinuxProcessEnvironmentContractTests : ProcessEnvironmentContractTests
{
    protected override Task<IProcessEnvironmentHarness> CreateHarnessAsync() =>
        Task.FromResult<IProcessEnvironmentHarness>(new Harness_());

    private sealed class Harness_ : IProcessEnvironmentHarness
    {
        private readonly LinuxSandbox _sandbox = new();

        public IProcessEnvironment Open() =>
            new LinuxProcessEnvironment(new LinuxEnvironmentOptions { Home = _sandbox.Work, Variable = _ => null });

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

[SupportedOSPlatform("linux")]
public sealed class LinuxDeviceConditionsContractTests : DeviceConditionsContractTests
{
    protected override Task<IDeviceConditionsHarness> CreateHarnessAsync() =>
        Task.FromResult<IDeviceConditionsHarness>(new Harness_());

    private sealed class Harness_ : IDeviceConditionsHarness
    {
        public IDeviceConditions Conditions { get; } = new LinuxDeviceConditions();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

[SupportedOSPlatform("linux")]
public sealed class LinuxTrashBinContractTests : TrashBinContractTests
{
    protected override Task<ITrashBinHarness> CreateHarnessAsync() => Task.FromResult<ITrashBinHarness>(new Harness_());

    private sealed class Harness_ : ITrashBinHarness
    {
        private readonly LinuxSandbox _sandbox = new();

        public Harness_() => Trash = new LinuxTrashBin(new() { Home = _sandbox.Work, Variable = _ => null });

        public ITrashBin Trash { get; }

        public LocalPath CreateFile(string name)
        {
            var path = Path.Combine(_sandbox.Work, name);
            File.WriteAllText(path, name);
            return new LocalPath(path);
        }

        public bool Exists(LocalPath path) => File.Exists(path.Value);

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
