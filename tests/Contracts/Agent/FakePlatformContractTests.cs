using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contract.Tests.Agent.Platform;

namespace DeviceCloud.Contract.Tests.Agent;

// The in-memory fakes pass the same suites as the real adapters, so tests/Unit/Agent can trust them.
public sealed class InMemoryFileSystemContractTests : FileSystemContractTests
{
    protected override Task<IFileSystemHarness> CreateHarnessAsync() => Task.FromResult<IFileSystemHarness>(new Harness_());

    [Theory]
    [InlineData("vfat")]
    [InlineData("exfat")]
    public async Task File_identity_is_not_stable_on_fat_volumes(string type)
    {
        var fs = new InMemoryFileSystem();
        var usb = new LocalPath("/media/usb");
        fs.Mount(usb, new VolumeInfo(type, "1234-ABCD", IsNetwork: false, FileIdentityStable: false));

        Assert.False((await fs.GetVolumeInfoAsync(usb, Ct)).FileIdentityStable);
        Assert.True((await fs.GetVolumeInfoAsync(new LocalPath("/media"), Ct)).FileIdentityStable);
    }

    [Fact]
    public async Task A_mount_point_inside_a_folder_is_a_link_and_as_a_root_it_is_a_directory()
    {
        var fs = new InMemoryFileSystem();
        var usb = new LocalPath("/home/usb");
        fs.Mount(usb, new VolumeInfo("ext4", "other", IsNetwork: false, FileIdentityStable: true));

        var entries = new List<FsEntry>();
        await foreach (var entry in fs.EnumerateAsync(new LocalPath("/home"), Ct))
            entries.Add(entry);

        Assert.Equal(FsEntryType.Link, Assert.Single(entries).Type);
        Assert.Equal(FsEntryType.Directory, (await fs.ProbeSourceRootAsync(usb, Ct)).Type);
    }

    [Fact]
    public async Task An_unmounted_mount_point_is_reported_as_empty_mount_point()
    {
        var fs = new InMemoryFileSystem();
        var usb = new LocalPath("/media/usb");
        fs.Mount(usb, new VolumeInfo("ext4", "other", IsNetwork: false, FileIdentityStable: true));
        fs.WriteFile(usb.Append("a"), [1]);

        fs.Unmount(usb);

        var probe = await fs.ProbeSourceRootAsync(usb, Ct);
        Assert.True(probe.IsEmptyMountPoint);
        Assert.Equal("root-volume", probe.Identity?.VolumeId);
        Assert.Null(await fs.StatAsync(usb.Append("a"), Ct));
    }

    [Fact]
    public async Task An_unreadable_folder_fails_to_list()
    {
        var fs = new InMemoryFileSystem();
        fs.AddDirectory(new LocalPath("/private"));
        fs.DenyRead(new LocalPath("/private"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
        {
            await foreach (var _ in fs.EnumerateAsync(new LocalPath("/private"), Ct)) { }
        });
    }

    private sealed class Harness_ : IFileSystemHarness
    {
        private readonly InMemoryFileSystem _fs = new();

        public Harness_() => _fs.AddDirectory(Root);

        public IFileSystem FileSystem => _fs;
        public LocalPath Root { get; } = new("/scratch");
        public bool FileIdentityStable => true;
        public void CreateDirectory(LocalPath path) => _fs.AddDirectory(path);
        public void WriteFile(LocalPath path, byte[] content) => _fs.WriteFile(path, content);
        public void Move(LocalPath from, LocalPath to) => _fs.Move(from, to);
        public void CreateLink(LocalPath link, LocalPath target) => _fs.AddLink(link, target);
        public IDisposable Lock(LocalPath path) => _fs.Lock(path);
        public void MakeWritableByOthers(LocalPath directory) => _fs.MakeWritableByOthers(directory);

        public void CreateUndecodableFile(LocalPath directory)
        {
            var path = directory.Append("odd\uFFFD.txt");
            _fs.WriteFile(path, []);
            _fs.SetAttributes(path, FsEntryAttributes.UndecodableName);
        }

        public byte[]? ReadFile(LocalPath path) => _fs.ReadFile(path);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class InMemoryCredentialStoreContractTests : CredentialStoreContractTests
{
    protected override Task<ICredentialStoreHarness> CreateHarnessAsync() => Task.FromResult<ICredentialStoreHarness>(new Harness_());

    private sealed class Harness_ : ICredentialStoreHarness
    {
        private readonly InMemoryCredentialStorage _storage = new();

        public ICredentialStore OpenStore() => new InMemoryCredentialStore(_storage);
        public void MakeReadableByOthers() => _storage.ReadableByOthers = true;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class FakeDeviceConditionsContractTests : DeviceConditionsContractTests
{
    protected override Task<IDeviceConditionsHarness> CreateHarnessAsync() => Task.FromResult<IDeviceConditionsHarness>(new Harness_());

    private sealed class Harness_ : IDeviceConditionsHarness
    {
        public IDeviceConditions Conditions { get; } = new FakeDeviceConditions();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class InMemoryStartupRegistrationContractTests : StartupRegistrationContractTests
{
    protected override Task<IStartupRegistrationHarness> CreateHarnessAsync() => Task.FromResult<IStartupRegistrationHarness>(new Harness_());

    private sealed class Harness_ : IStartupRegistrationHarness
    {
        public IStartupRegistration Registration { get; } = new InMemoryStartupRegistration();
        public LocalPath Executable(string name) => new("/opt/" + name);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class FakeProcessEnvironmentContractTests : ProcessEnvironmentContractTests
{
    protected override Task<IProcessEnvironmentHarness> CreateHarnessAsync() => Task.FromResult<IProcessEnvironmentHarness>(new Harness_());

    private sealed class Harness_ : IProcessEnvironmentHarness
    {
        private readonly FakeInstanceLock _lock = new();

        public IProcessEnvironment Open() => new FakeProcessEnvironment(_lock);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class InMemoryTrashBinContractTests : TrashBinContractTests
{
    protected override Task<ITrashBinHarness> CreateHarnessAsync() => Task.FromResult<ITrashBinHarness>(new Harness_());

    [Fact]
    public async Task Without_a_trash_the_file_stays()
    {
        var fs = new InMemoryFileSystem();
        var file = new LocalPath("/a.txt");
        fs.WriteFile(file, [1]);

        var result = await new InMemoryTrashBin(fs) { Available = false }.MoveToTrashAsync(file, Ct);

        Assert.Equal(TrashResult.NotAvailable, result);
        Assert.NotNull(fs.ReadFile(file));
    }

    [Fact]
    public async Task A_moved_file_leaves_its_place_and_is_recorded()
    {
        var fs = new InMemoryFileSystem();
        var file = new LocalPath("/a.txt");
        fs.WriteFile(file, [1]);
        var trash = new InMemoryTrashBin(fs);

        Assert.Equal(TrashResult.Moved, await trash.MoveToTrashAsync(file, Ct));
        Assert.Equal([file], trash.Trashed);
        Assert.Null(fs.ReadFile(file));
        await Assert.ThrowsAsync<FileNotFoundException>(() => trash.MoveToTrashAsync(file, Ct));
    }

    private sealed class Harness_ : ITrashBinHarness
    {
        private readonly InMemoryFileSystem _fs = new();

        public Harness_() => Trash = new InMemoryTrashBin(_fs);

        public ITrashBin Trash { get; }

        public LocalPath CreateFile(string name)
        {
            var path = new LocalPath("/" + name);
            _fs.WriteFile(path, [1]);
            return path;
        }

        public bool Exists(LocalPath path) => _fs.ReadFile(path) is not null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class InMemoryChangeWatcherContractTests : ChangeWatcherContractTests
{
    protected override Task<IChangeWatcherHarness> CreateHarnessAsync() => Task.FromResult<IChangeWatcherHarness>(new Harness_());

    private sealed class Harness_ : IChangeWatcherHarness
    {
        private readonly InMemoryFileSystem _fs = new();
        private readonly InMemoryChangeWatcher _watcher;

        public Harness_()
        {
            _fs.AddDirectory(Root);
            _watcher = new InMemoryChangeWatcher(_fs);
        }

        public IChangeWatcher Watcher => _watcher;
        public LocalPath Root { get; } = new("/watched");
        public void CreateDirectory(LocalPath path) => _fs.AddDirectory(path);
        public void WriteFile(LocalPath path, byte[] content) => _fs.WriteFile(path, content);
        public void DeleteFile(LocalPath path) => _fs.Remove(path);
        public void MoveDirectory(LocalPath from, LocalPath to) => _fs.Move(from, to);
        public void ChangeAttributes(LocalPath file) => _fs.SetAttributes(file, FsEntryAttributes.Hidden);
        public void Overflow() => _watcher.Overflow();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class InMemoryLogFolderContractTests : LogFolderContractTests
{
    protected override Task<ILogFolderHarness> CreateHarnessAsync() => Task.FromResult<ILogFolderHarness>(new Harness_());

    private sealed class Harness_ : ILogFolderHarness
    {
        private readonly InMemoryLogFolder _folder = new();

        public ILogFolder Open() => _folder;

        public string? Read(string name) => _folder.Read(name);

        public void DeleteFolder() => _folder.Clear();

        public void PlantLink(string name) => _folder.PlantLink(name);

        // The fake has nothing outside the folder a link could reach, nor other users.
        public string Victim() => "untouched";

        public bool IsPrivate(string name) => true;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
