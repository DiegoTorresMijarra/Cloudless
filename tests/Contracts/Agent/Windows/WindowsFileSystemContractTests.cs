using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Windows;
using DeviceCloud.Contract.Tests.Agent.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Windows;

// The Windows adapters pass the suites of the ports (ADR-0017). The inherited facts are not WindowsFacts, so the category
// is set on the class; this file is only compiled on Windows.
[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsFileSystemContractTests : FileSystemContractTests
{
    protected override Task<IFileSystemHarness> CreateHarnessAsync() => Task.FromResult<IFileSystemHarness>(new Harness_());

    private sealed class Harness_ : IFileSystemHarness
    {
        private readonly WindowsSandbox _sandbox = new();

        public Harness_()
        {
            Root = new LocalPath(WindowsPaths.Normalize(Path.Combine(_sandbox.Work, "root")));
            CreateDirectory(Root);
        }

        public IFileSystem FileSystem { get; } = new WindowsFileSystem();

        public LocalPath Root { get; }

        public bool FileIdentityStable => true;

        public void CreateDirectory(LocalPath path) => Directory.CreateDirectory(path.Value);

        public void WriteFile(LocalPath path, byte[] content) => File.WriteAllBytes(path.Value, content);

        public void Move(LocalPath from, LocalPath to)
        {
            if (Directory.Exists(from.Value))
                Directory.Move(from.Value, to.Value);
            else
                File.Move(from.Value, to.Value);
        }

        public void CreateLink(LocalPath link, LocalPath target)
        {
            if (Directory.Exists(target.Value))
                WindowsSandbox.Junction(link.Value, target.Value);
            else
                File.CreateSymbolicLink(link.Value, target.Value);
        }

        public IDisposable Lock(LocalPath path) => new FileStream(path.Value, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        public void MakeWritableByOthers(LocalPath directory)
        {
            var folder = new DirectoryInfo(directory.Value);
            var security = folder.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Modify, AccessControlType.Allow));
            folder.SetAccessControl(security);
        }

        public void CreateUndecodableFile(LocalPath directory) =>
            File.WriteAllBytes(Path.Combine(directory.Value, "bad\uD800.txt"), [1]);

        public byte[]? ReadFile(LocalPath path) => File.Exists(path.Value) ? File.ReadAllBytes(path.Value) : null;

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsChangeWatcherContractTests : ChangeWatcherContractTests
{
    protected override Task<IChangeWatcherHarness> CreateHarnessAsync() =>
        Task.FromResult<IChangeWatcherHarness>(new Harness_());

    private sealed class Harness_ : IChangeWatcherHarness
    {
        private readonly WindowsSandbox _sandbox = new();
        private readonly WindowsChangeWatcher _watcher = new();

        public Harness_() => Root = new LocalPath(WindowsPaths.Normalize(_sandbox.Work));

        public IChangeWatcher Watcher => _watcher;

        public LocalPath Root { get; }

        public void CreateDirectory(LocalPath path) => Directory.CreateDirectory(path.Value);

        public void WriteFile(LocalPath path, byte[] content) => File.WriteAllBytes(path.Value, content);

        public void DeleteFile(LocalPath path) => File.Delete(path.Value);

        public void MoveDirectory(LocalPath from, LocalPath to) => Directory.Move(from.Value, to.Value);

        public void ChangeAttributes(LocalPath file) => File.SetAttributes(file.Value, FileAttributes.Hidden);

        public void Overflow() => _watcher.Fail(new InternalBufferOverflowException());

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
