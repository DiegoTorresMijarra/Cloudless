using System.Globalization;
using System.Runtime.CompilerServices;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Fakes;

/// <summary>
/// A file system in memory with links, mount points, locks and permissions.
/// Like lstat, intermediate links are followed and the last segment is not.
/// </summary>
public sealed class InMemoryFileSystem(PathRules? rules = null) : IFileSystem
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Folder> _roots = new(StringComparer.OrdinalIgnoreCase);
    private long _lastId;

    public PathRules Rules { get; } = rules ?? PathRules.Linux;

    /// <summary>Raised with the folder whose direct content changed.</summary>
    public event Action<LocalPath>? DirectoryChanged;

    /// <summary>A folder was created or moved in.</summary>
    public event Action<LocalPath>? DirectoryAppeared;

    /// <summary>Raised just before a folder is listed.</summary>
    public Action<LocalPath>? Enumerating { get; set; }

    /// <summary>Raised after a file is opened for reading, so a test can change it while it is being read.</summary>
    public Action<LocalPath>? Opened { get; set; }

    private VolumeInfo RootVolume =>
        new(Rules.CaseSensitive ? "ext4" : "NTFS", "root-volume", IsNetwork: false, FileIdentityStable: true);

    public void AddDirectory(LocalPath path)
    {
        bool added;
        lock (_gate)
        {
            added = Find(path) is null;
            EnsureFolder(path);
        }

        if (added && path.Parent is { } parent)
        {
            Changed(parent);
            DirectoryAppeared?.Invoke(path);
        }
    }

    public void WriteFile(LocalPath path, byte[] content)
    {
        var parent = Parent(path);
        lock (_gate)
        {
            var folder = EnsureFolder(parent);
            if (!folder.Children.TryGetValue(path.Name, out var node))
                folder.Children[path.Name] = node = new FileNode(NextId());
            var file = node as FileNode ?? throw new IOException($"Not a file: {path}");
            file.Content = [.. content];
            file.MTime = DateTimeOffset.UtcNow;
        }

        Changed(parent);
    }

    public void SetLastWriteTime(LocalPath path, DateTimeOffset time)
    {
        lock (_gate)
            (Find(path) ?? throw new FileNotFoundException("Nothing to change.", path.Value)).MTime = time.ToUniversalTime();
    }

    public void SetAttributes(LocalPath path, FsEntryAttributes attributes)
    {
        lock (_gate)
            (Find(path) ?? throw new FileNotFoundException("Nothing to change.", path.Value)).Attributes = attributes;
        Changed(Parent(path));
    }

    /// <summary>Null if there is no file at the path.</summary>
    public byte[]? ReadFile(LocalPath path)
    {
        lock (_gate)
            return Find(path) is FileNode file ? [.. file.Content] : null;
    }

    public void AddLink(LocalPath link, LocalPath target)
    {
        var parent = Parent(link);
        lock (_gate)
            EnsureFolder(parent).Children.Add(link.Name, new LinkNode(NextId(), target));
        Changed(parent);
    }

    public void Move(LocalPath from, LocalPath to)
    {
        var source = Parent(from);
        var destination = Parent(to);
        bool movedFolder;
        lock (_gate)
        {
            var folder = FindExisting(source) as Folder ?? throw new DirectoryNotFoundException(source.Value);
            if (!folder.Children.TryGetValue(from.Name, out var node))
                throw new FileNotFoundException("Nothing to move.", from.Value);
            EnsureFolder(destination).Children.Add(to.Name, node);
            folder.Children.Remove(from.Name);
            movedFolder = node is Folder;
        }

        Changed(source);
        Changed(destination);
        if (movedFolder)
            DirectoryAppeared?.Invoke(to);
    }

    public void Remove(LocalPath path)
    {
        var parent = Parent(path);
        lock (_gate)
        {
            if (Find(parent) is not Folder folder || !folder.Children.Remove(path.Name))
                throw new FileNotFoundException("Nothing to remove.", path.Value);
        }

        Changed(parent);
    }

    /// <summary>
    /// Gives the folder a file id of the caller's choosing and, with it, its own device, as the root of a subvolume has:
    /// ids are only unique per device.
    /// </summary>
    public void MakeSubvolumeRoot(LocalPath directory, FileId id, string? device)
    {
        lock (_gate)
        {
            var folder = EnsureFolder(directory);
            folder.FileId = id;
            folder.Device = device;
        }
    }

    /// <summary>Exclusive lock until disposed.</summary>
    public IDisposable Lock(LocalPath path)
    {
        lock (_gate)
        {
            var file = Find(path) as FileNode ?? throw new FileNotFoundException("Nothing to lock.", path.Value);
            file.Locks++;
            return new Unlocker(this, file);
        }
    }

    public void MakeWritableByOthers(LocalPath directory)
    {
        lock (_gate)
            (Find(directory) as Folder ?? throw new DirectoryNotFoundException(directory.Value)).WritableByOthers = true;
    }

    public void DenyRead(LocalPath path)
    {
        lock (_gate)
            (Find(path) ?? throw new FileNotFoundException("Nothing to deny.", path.Value)).ReadDenied = true;
    }

    /// <summary>Mounts an empty volume on the folder, hiding what it had.</summary>
    public void Mount(LocalPath path, VolumeInfo volume)
    {
        lock (_gate)
        {
            var folder = EnsureFolder(path);
            folder.Hidden = folder.Children;
            folder.Children = NewChildren();
            folder.Volume = volume;
            folder.IsMountPoint = true;
        }
    }

    public void Unmount(LocalPath path)
    {
        lock (_gate)
        {
            if (Find(path) is not Folder { Volume: not null } folder)
                throw new IOException($"Nothing mounted on {path}");
            folder.Children = folder.Hidden!;
            folder.Hidden = null;
            folder.Volume = null;
        }
    }

    public Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var (node, volume) = Resolve(root);
            if (node is null)
                return Task.FromResult(new SourceRootProbe(false, null, null, null, false));

            var emptyMountPoint = node is Folder { IsMountPoint: true, Volume: null, Children.Count: 0 };
            var identity = new RootIdentity(volume.VolumeId, node.FileId);
            return Task.FromResult(new SourceRootProbe(true, TypeOf(node), volume, identity, emptyMountPoint, DeviceOf(root)));
        }
    }

    public async IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, [EnumeratorCancellation] CancellationToken ct)
    {
        Enumerating?.Invoke(directory);
        List<FsEntry> entries;
        lock (_gate)
        {
            var folder = Find(directory) switch
            {
                Folder f => f,
                LinkNode => throw new UnsafePathException(directory, UnsafePathReason.Link),
                null => throw new DirectoryNotFoundException(directory.Value),
                _ => throw new IOException($"Not a folder: {directory}"),
            };
            if (folder.ReadDenied)
                throw new UnauthorizedAccessException(directory.Value);
            entries = folder.Children.Select(child => Entry(directory.Append(child.Key), child.Value)).ToList();
        }

        await Task.CompletedTask;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            yield return entry;
        }
    }

    public Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult(Find(path) is { } node ? Entry(path, node) : null);
    }

    public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var (node, volume) = Resolve(path);
            return node is null ? throw new DirectoryNotFoundException(path.Value) : Task.FromResult(volume);
        }
    }

    public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ReadHandle handle;
        lock (_gate)
        {
            var file = Find(path) switch
            {
                FileNode f => f,
                LinkNode => throw new UnsafePathException(path, UnsafePathReason.Link),
                null => throw new FileNotFoundException("No such file.", path.Value),
                _ => throw new UnauthorizedAccessException(path.Value),
            };
            if (file.ReadDenied)
                throw new UnauthorizedAccessException(path.Value);
            if (file.Locks > 0)
                throw new FileLockedException(path);
            handle = new ReadHandle(new MemoryStream([.. file.Content], writable: false));
        }

        Opened?.Invoke(path);
        return Task.FromResult(handle);
    }

    public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var folder = Find(root) switch
            {
                Folder f => f,
                LinkNode => throw new UnsafePathException(root, UnsafePathReason.Link),
                null => throw new DirectoryNotFoundException(root.Value),
                _ => throw new UnsafePathException(root, UnsafePathReason.NotADirectory),
            };
            if (folder.WritableByOthers)
                throw new UnsafePathException(root, UnsafePathReason.WritableByOthers);
            return Task.FromResult<DirectoryHandle>(new OpenFolder(root, folder));
        }
    }

    public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Own(parent).Folder;
        RequireValidName(name);
        var path = parent.Path.Append(name);
        var created = false;
        Folder child;
        lock (_gate)
        {
            if (!folder.Children.TryGetValue(name, out var node))
            {
                folder.Children[name] = node = NewFolder();
                created = true;
            }

            child = node switch
            {
                Folder { Volume: null } f => f,
                Folder or LinkNode => throw new UnsafePathException(path, UnsafePathReason.Link),
                _ => throw new UnsafePathException(path, UnsafePathReason.NotADirectory),
            };
        }

        if (created)
            Changed(parent.Path);
        return Task.FromResult<DirectoryHandle>(new OpenFolder(path, child));
    }

    public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Own(dir).Folder;
        TempFile temp;
        lock (_gate)
        {
            var node = new FileNode(NextId());
            temp = new TempFile(this, folder, node, $".dc-restore-{node.Id.ToString(CultureInfo.InvariantCulture)}.tmp");
            folder.Children.Add(temp.TempName, node);
        }

        Changed(dir.Path);
        return Task.FromResult<WriteHandle>(temp);
    }

    public Task CommitTempAsync(WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Own(dir).Folder;
        RequireValidName(name);
        if (temp is not TempFile file || file.Folder != folder || file.Committed)
            throw new ArgumentException("Not a pending temporary of this folder.", nameof(temp));

        lock (_gate)
        {
            if (folder.Children.TryGetValue(name, out var existing) && (existing is Folder || !replace))
                throw new IOException($"Already exists: {dir.Path.Append(name)}");
            file.Node.Content = file.Written();
            file.Node.MTime = mtime.ToUniversalTime();
            folder.Children.Remove(file.TempName);
            folder.Children[name] = file.Node;
            file.Committed = true;
        }

        Changed(dir.Path);
        return Task.CompletedTask;
    }

    public Task<FsEntry?> StatAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Own(dir).Folder;
        RequireValidName(name);
        lock (_gate)
        {
            return Task.FromResult(
                folder.Children.TryGetValue(name, out var node) ? Entry(dir.Path.Append(name), node) : null);
        }
    }

    public Task<ReadHandle> OpenReadAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Own(dir).Folder;
        RequireValidName(name);
        var path = dir.Path.Append(name);
        ReadHandle handle;
        lock (_gate)
        {
            var file = folder.Children.GetValueOrDefault(name) switch
            {
                FileNode f => f,
                LinkNode => throw new UnsafePathException(path, UnsafePathReason.Link),
                null => throw new FileNotFoundException("No such file.", path.Value),
                _ => throw new IOException($"Not a regular file: {path}"),
            };
            if (file.ReadDenied)
                throw new UnauthorizedAccessException(path.Value);
            if (file.Locks > 0)
                throw new FileLockedException(path);
            handle = new ReadHandle(new MemoryStream([.. file.Content], writable: false));
        }

        Opened?.Invoke(path);
        return Task.FromResult(handle);
    }

    public Task RenameAsync(DirectoryHandle dir, string name, string newName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Own(dir).Folder;
        RequireValidName(name);
        RequireValidName(newName);
        lock (_gate)
        {
            if (!folder.Children.TryGetValue(name, out var node))
                throw new FileNotFoundException("No such file.", dir.Path.Append(name).Value);
            if (folder.Children.ContainsKey(newName))
                throw new IOException($"Already exists: {dir.Path.Append(newName)}");
            folder.Children.Remove(name);
            folder.Children[newName] = node;
        }

        Changed(dir.Path);
        return Task.CompletedTask;
    }

    public Task DeleteFileAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Own(dir).Folder;
        RequireValidName(name);
        lock (_gate)
        {
            if (!folder.Children.TryGetValue(name, out var node))
                return Task.CompletedTask;
            if (node is Folder)
                throw new IOException($"Not a file: {dir.Path.Append(name)}");
            folder.Children.Remove(name);
        }

        Changed(dir.Path);
        return Task.CompletedTask;
    }

    private void Discard(TempFile temp)
    {
        lock (_gate)
        {
            if (temp.Folder.Children.TryGetValue(temp.TempName, out var node) && node == temp.Node)
                temp.Folder.Children.Remove(temp.TempName);
        }
    }

    private static OpenFolder Own(DirectoryHandle handle) =>
        handle as OpenFolder ?? throw new ArgumentException("The handle belongs to another file system.", nameof(handle));

    private static LocalPath Parent(LocalPath path) =>
        path.Parent ?? throw new ArgumentException("A root has no parent.", nameof(path));

    private void RequireValidName(string name)
    {
        if (!Rules.IsValidName(name))
            throw new ArgumentException($"Invalid name: '{name}'.", nameof(name));
    }

    private void Changed(LocalPath directory) => DirectoryChanged?.Invoke(directory);

    private long NextId() => Interlocked.Increment(ref _lastId);

    private Dictionary<string, Node> NewChildren() => new(Rules.NameComparer);

    private Folder NewFolder() => new(NextId()) { Children = NewChildren() };

    private Folder Root(string root)
    {
        if (!_roots.TryGetValue(root, out var folder))
            _roots[root] = folder = NewFolder();
        return folder;
    }

    private Node? Find(LocalPath path) => Resolve(path).Node;

    private Node FindExisting(LocalPath path) => Find(path) ?? throw new DirectoryNotFoundException(path.Value);

    private (Node? Node, VolumeInfo Volume) Resolve(LocalPath path, int depth = 0)
    {
        if (path.Parent is not { } parent)
            return (Root(path.Value), Root(path.Value).Volume ?? RootVolume);

        var (container, volume) = Resolve(parent, depth);
        while (container is LinkNode link && depth++ < 8)
            (container, volume) = Resolve(link.Target, depth);

        if (container is not Folder folder || !folder.Children.TryGetValue(path.Name, out var node))
            return (null, volume);
        return (node, (node as Folder)?.Volume ?? volume);
    }

    private Folder EnsureFolder(LocalPath path)
    {
        if (path.Parent is not { } parent)
            return Root(path.Value);

        var container = EnsureFolder(parent);
        if (!container.Children.TryGetValue(path.Name, out var node))
            container.Children[path.Name] = node = NewFolder();
        return node switch
        {
            Folder folder => folder,
            LinkNode link => EnsureFolder(link.Target),
            _ => throw new IOException($"Not a folder: {path}"),
        };
    }

    private static FsEntryType TypeOf(Node node) => node switch
    {
        FileNode => FsEntryType.File,
        Folder => FsEntryType.Directory,
        _ => FsEntryType.Link,
    };

    // Seen from its parent folder, a mounted volume is not followed, like a link.
    /// <summary>The device of the nearest folder above, or itself, that was given one.</summary>
    private string? DeviceOf(LocalPath path)
    {
        for (LocalPath? at = path; at is not null; at = at.Parent)
        {
            if (Find(at) is Folder { Device: { } device })
                return device;
        }

        return null;
    }

    private FsEntry Entry(LocalPath path, Node node) => new(
        path.Name,
        path,
        node is Folder { Volume: not null } ? FsEntryType.Link : TypeOf(node),
        node is FileNode file ? file.Content.Length : 0,
        node.MTime,
        node.Attributes,
        node.FileId,
        DeviceOf(path));

    private abstract class Node(long id)
    {
        public long Id { get; } = id;
        public FileId FileId { get; set; } = new(id.ToString(CultureInfo.InvariantCulture));
        public DateTimeOffset MTime { get; set; } = DateTimeOffset.UtcNow;
        public bool ReadDenied { get; set; }
        public FsEntryAttributes Attributes { get; set; }
    }

    private sealed class FileNode(long id) : Node(id)
    {
        public byte[] Content { get; set; } = [];
        public int Locks { get; set; }
    }

    private sealed class LinkNode(long id, LocalPath target) : Node(id)
    {
        public LocalPath Target { get; } = target;
    }

    private sealed class Folder(long id) : Node(id)
    {
        public required Dictionary<string, Node> Children { get; set; }
        public Dictionary<string, Node>? Hidden { get; set; }
        public VolumeInfo? Volume { get; set; }
        public string? Device { get; set; }
        public bool IsMountPoint { get; set; }
        public bool WritableByOthers { get; set; }
    }

    private sealed class Unlocker(InMemoryFileSystem owner, FileNode file) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (owner._gate)
            {
                if (!_disposed)
                    file.Locks--;
                _disposed = true;
            }
        }
    }

    private sealed class OpenFolder(LocalPath path, Folder folder) : DirectoryHandle
    {
        public override LocalPath Path => path;
        public Folder Folder => folder;
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TempFile(InMemoryFileSystem owner, Folder folder, FileNode node, string name) : WriteHandle
    {
        private readonly MemoryStream _content = new();

        public Folder Folder => folder;
        public FileNode Node => node;
        public bool Committed { get; set; }
        public override string TempName => name;
        public override Stream Content => _content;

        public byte[] Written() => _content.ToArray();

        public override async ValueTask DisposeAsync()
        {
            if (!Committed)
                owner.Discard(this);
            await _content.DisposeAsync();
        }
    }
}
