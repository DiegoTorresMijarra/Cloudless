using System.Runtime.CompilerServices;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Fakes;

public sealed class InMemoryFileSystem(PathRules? rules = null) : IFileSystem
{
    public PathRules Rules { get; } = rules ?? PathRules.Linux;

    public void AddDirectory(LocalPath path) { }
    public void WriteFile(LocalPath path, byte[] content) { }
    public byte[]? ReadFile(LocalPath path) => null;
    public void AddLink(LocalPath link, LocalPath target) { }
    public void Move(LocalPath from, LocalPath to) { }
    public void Remove(LocalPath path) { }
    public IDisposable Lock(LocalPath path) => new MemoryStream();
    public void MakeWritableByOthers(LocalPath directory) { }
    public void DenyRead(LocalPath path) { }
    public void Mount(LocalPath path, VolumeInfo volume) { }
    public void Unmount(LocalPath path) { }

    public Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct) =>
        Task.FromResult(new SourceRootProbe(false, null, null, null, false));

    public async IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield break;
    }

    public Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct) => Task.FromResult<FsEntry?>(null);

    public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct) =>
        Task.FromResult(new VolumeInfo("", "", true, false));

    public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct) => Task.FromResult(new ReadHandle(new MemoryStream()));

    public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct) =>
        Task.FromResult<DirectoryHandle>(new Folder(root));

    public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct) =>
        Task.FromResult<DirectoryHandle>(new Folder(parent.Path));

    public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct) => Task.FromResult<WriteHandle>(new Temp());

    public Task CommitTempAsync(WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct) =>
        Task.CompletedTask;

    private sealed class Folder(LocalPath path) : DirectoryHandle
    {
        public override LocalPath Path => path;
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Temp : WriteHandle
    {
        public override string TempName => "";
        public override Stream Content { get; } = new MemoryStream();
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
