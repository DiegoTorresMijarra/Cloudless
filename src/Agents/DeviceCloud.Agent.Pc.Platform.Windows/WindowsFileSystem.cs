using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>Windows disks (agente-pc.md 2.4 and 9).</summary>
public sealed class WindowsFileSystem : IFileSystem
{
    public PathRules Rules => PathRules.Windows;

    public Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct) => throw new NotImplementedException();

    public IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, CancellationToken ct) => throw new NotImplementedException();

    public Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct) => throw new NotImplementedException();

    public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct) => throw new NotImplementedException();

    public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct) => throw new NotImplementedException();

    public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct) => throw new NotImplementedException();

    public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct) =>
        throw new NotImplementedException();

    public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct) => throw new NotImplementedException();

    public Task CommitTempAsync(
        WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct) =>
        throw new NotImplementedException();
}
