using System.Diagnostics;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using Xunit;
using Xunit.Abstractions;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>The scan over a real tree on disk.</summary>
public sealed class ScanEngineTests(ITestOutputHelper output)
{
    [Fact]
    public async Task A_tree_of_ten_thousand_unchanged_files_is_scanned_without_reading_any()
    {
        var root = Directory.CreateTempSubdirectory("agent-scan-");
        try
        {
            for (var folder = 0; folder < 100; folder++)
            {
                var directory = root.CreateSubdirectory($"d{folder:D3}");
                for (var file = 0; file < 100; file++)
                    File.WriteAllText(Path.Combine(directory.FullName, $"f{file:D3}.txt"), $"{folder}/{file}");
            }

            var files = new DiskFileSystem();
            var engine = new ScanEngine(files, new Environment(new LocalPath(root.FullName + "-agent")));
            var job = Guid.NewGuid();
            ScanRequest Request(IReadOnlyList<IndexEntry> index) =>
                new(job, "Docs", new LocalPath(root.FullName), null, new ScanLimits(1_000_000), index);

            var first = await engine.ScanAsync(Request([]), default);
            Assert.Equal(10_000, first.Candidates.Count);
            Assert.Equal(10_000, files.Opened);

            var index = first.Candidates
                .Select(c => new IndexEntry(
                    job, "Docs", c.RelativePath, c.Size, c.MTimeUtc, c.Sha256, c.FileIdentity, IndexEntryState.Confirmed,
                    "created", Guid.Empty, DateTimeOffset.UtcNow))
                .ToList();
            files.Opened = 0;

            var clock = Stopwatch.StartNew();
            var second = await engine.ScanAsync(Request(index), default);
            clock.Stop();

            output.WriteLine($"10000 unchanged files scanned in {clock.ElapsedMilliseconds} ms");
            Assert.Empty(second.Candidates);
            Assert.Equal(10_000, second.SeenPaths.Count);
            Assert.Equal(0, files.Opened);
            Assert.True(second.IsComplete);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class Environment(LocalPath folder) : IProcessEnvironment
    {
        public bool IsPrivilegedUser => false;

        public string MachineId => "machine";

        public AgentPaths Paths { get; } = new(folder, folder, folder, folder);

        public void EnterLowPriority()
        {
        }

        public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>The reading side of the port over <c>System.IO</c>, until the Linux adapter exists (0193).</summary>
    private sealed class DiskFileSystem : IFileSystem
    {
        public int Opened { get; set; }

        public PathRules Rules => PathRules.Linux;

        public Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct) => Task.FromResult(
            new SourceRootProbe(
                Directory.Exists(root.Value), FsEntryType.Directory, new VolumeInfo("ext4", "disk", false, true), null, false));

        public async IAsyncEnumerable<FsEntry> EnumerateAsync(
            LocalPath directory, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var info in new DirectoryInfo(directory.Value).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                yield return Entry(info);
            }
        }

        public Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct)
        {
            var info = new FileInfo(path.Value);
            return Task.FromResult<FsEntry?>(info.Exists ? Entry(info) : null);
        }

        public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct)
        {
            Opened++;
            return Task.FromResult(new ReadHandle(File.OpenRead(path.Value)));
        }

        private static FsEntry Entry(FileSystemInfo info) => new(
            info.Name,
            new LocalPath(info.FullName),
            info is DirectoryInfo ? FsEntryType.Directory : FsEntryType.File,
            info is FileInfo file ? file.Length : 0,
            info.LastWriteTimeUtc,
            FsEntryAttributes.None,
            null);

        public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct) => throw new NotSupportedException();

        public Task<FsEntry?> StatAsync(DirectoryHandle dir, string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<ReadHandle> OpenReadAsync(DirectoryHandle dir, string name, CancellationToken ct) => throw new NotSupportedException();

        public Task RenameAsync(DirectoryHandle dir, string name, string newName, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteFileAsync(DirectoryHandle dir, string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct) => throw new NotSupportedException();

        public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct) => throw new NotSupportedException();

        public Task CommitTempAsync(WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct) => throw new NotSupportedException();
    }
}
