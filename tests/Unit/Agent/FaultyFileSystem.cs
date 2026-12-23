using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Contract.Tests.Agent.Fakes;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>The in-memory file system with probes and lstat that can be made to fail or lie.</summary>
internal sealed class FaultyFileSystem(InMemoryFileSystem inner) : IFileSystem
{
    public int Probes { get; private set; }

    /// <summary>Gets the number of the probe (from 1) and the true answer.</summary>
    public Func<int, SourceRootProbe, SourceRootProbe>? OnProbe { get; set; }

    public Action<LocalPath>? OnStat { get; set; }

    /// <summary>Paths that lstat finds although no listing shows them, as on a case-insensitive volume.</summary>
    public Func<LocalPath, FsEntry?>? Aliases { get; set; }

    public PathRules Rules => inner.Rules;

    public async Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct)
    {
        var probe = await inner.ProbeSourceRootAsync(root, ct);
        // Only the probes of the sources, which these tests keep under /mnt, not those of the folders of the agent.
        if (!root.Value.StartsWith("/mnt", StringComparison.Ordinal))
            return probe;

        Probes++;
        return OnProbe?.Invoke(Probes, probe) ?? probe;
    }

    public async Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct)
    {
        OnStat?.Invoke(path);
        return await inner.StatAsync(path, ct) ?? Aliases?.Invoke(path);
    }

    public IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, CancellationToken ct) => inner.EnumerateAsync(directory, ct);

    public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct) => inner.GetVolumeInfoAsync(path, ct);

    public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct) => inner.OpenReadAsync(path, ct);

    public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct) => inner.OpenDestinationRootAsync(root, ct);

    public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct) =>
        inner.OpenOrCreateChildDirectoryAsync(parent, name, ct);

    public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct) => inner.CreateTempAsync(dir, ct);

    public Task CommitTempAsync(
        WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct) =>
        inner.CommitTempAsync(temp, dir, name, replace, mtime, ct);
}
