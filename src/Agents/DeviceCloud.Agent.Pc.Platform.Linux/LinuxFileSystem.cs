using System.Runtime.CompilerServices;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

public sealed class LinuxFileSystemOptions
{
    public string MountInfoPath { get; init; } = "/proc/self/mountinfo";

    public string ByUuidPath { get; init; } = "/dev/disk/by-uuid";

    public string FstabPath { get; init; } = "/etc/fstab";
}

public sealed class LinuxFileSystem(LinuxFileSystemOptions? options = null) : IFileSystem
{
    private readonly LinuxFileSystemOptions _options = options ?? new();

    internal bool UseRenameNoReplace { get; init; } = true;

    public PathRules Rules => PathRules.Linux;

    public Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct) =>
        Task.FromResult(new SourceRootProbe(false, null, null, null, false));

    public async IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    public Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct) => Task.FromResult<FsEntry?>(null);

    public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct) =>
        Task.FromResult(new VolumeInfo(_options.MountInfoPath, "", false, false));

    public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct) =>
        Task.FromResult(new ReadHandle(Stream.Null));

    public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct) =>
        Task.FromResult<DirectoryHandle>(new Folder(root));

    public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct) =>
        Task.FromResult<DirectoryHandle>(new Folder(parent.Path));

    public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct) =>
        Task.FromResult<WriteHandle>(new Temp());

    public Task CommitTempAsync(
        WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct) =>
        UseRenameNoReplace ? Task.CompletedTask : Task.CompletedTask;

    private sealed class Folder(LocalPath path) : DirectoryHandle
    {
        public override LocalPath Path => path;

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Temp : WriteHandle
    {
        public override string TempName => "";

        public override Stream Content => Stream.Null;

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
