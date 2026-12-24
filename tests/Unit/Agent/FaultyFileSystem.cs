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

    /// <summary>Runs before a temporary is created; it can throw as a full disk or a folder without permission would.</summary>
    public Action<DirectoryHandle>? CreatingTemp { get; set; }

    /// <summary>Runs once a file of an open folder has been opened to be read: what is read is what it had then.</summary>
    public Action<LocalPath>? Reading { get; set; }

    /// <summary>Runs right after a temporary got its name.</summary>
    public Action<LocalPath>? Committed { get; set; }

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

    public Task<FsEntry?> StatAsync(DirectoryHandle dir, string name, CancellationToken ct) => inner.StatAsync(dir, name, ct);

    public async Task<ReadHandle> OpenReadAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        var handle = await inner.OpenReadAsync(dir, name, ct);
        Reading?.Invoke(dir.Path.Append(name));
        return handle;
    }

    public Task RenameAsync(DirectoryHandle dir, string name, string newName, CancellationToken ct) =>
        inner.RenameAsync(dir, name, newName, ct);

    public Task DeleteFileAsync(DirectoryHandle dir, string name, CancellationToken ct) => inner.DeleteFileAsync(dir, name, ct);

    public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct) => inner.OpenDestinationRootAsync(root, ct);

    public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct) =>
        inner.OpenOrCreateChildDirectoryAsync(parent, name, ct);

    public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct)
    {
        CreatingTemp?.Invoke(dir);
        return inner.CreateTempAsync(dir, ct);
    }

    public async Task CommitTempAsync(
        WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct)
    {
        await inner.CommitTempAsync(temp, dir, name, replace, mtime, ct);
        Committed?.Invoke(dir.Path.Append(name));
    }
}
