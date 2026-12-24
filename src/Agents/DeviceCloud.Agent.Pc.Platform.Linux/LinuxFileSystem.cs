using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>Where the adapter reads the facts about mounts; tests point these elsewhere.</summary>
public sealed class LinuxFileSystemOptions
{
    public string MountInfoPath { get; init; } = "/proc/self/mountinfo";

    public string ByUuidPath { get; init; } = "/dev/disk/by-uuid";

    public string FstabPath { get; init; } = "/etc/fstab";

    /// <summary>Read, with <see cref="GroupPath"/>, to tell whether a group is private to the user.</summary>
    public string PasswdPath { get; init; } = "/etc/passwd";

    public string GroupPath { get; init; } = "/etc/group";
}

/// <summary>Linux disks (agente-pc.md 2.3 and 9): nothing below the path that was asked for is ever followed.</summary>
public sealed class LinuxFileSystem(LinuxFileSystemOptions? options = null) : IFileSystem
{
    private const int StickyBit = 0x200;
    private const int WritableByGroup = 0x10; // 020
    private const int WritableByOthers = 0x02; // 002

    private readonly LinuxFileSystemOptions _options = options ?? new();

    /// <summary>False forces the fallback for file systems without <c>renameat2</c>.</summary>
    internal bool UseRenameNoReplace { get; init; } = true;

    public PathRules Rules => PathRules.Linux;

    public Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ct.ThrowIfCancellationRequested();

        var stat = Lstat(root);
        if (stat is null)
            return Task.FromResult(new SourceRootProbe(false, null, null, null, false));

        var canonical = Canonical(root);
        var table = Mounts();
        var mount = table.Holding(canonical, stat.MountId);
        var volume = Describe(mount, stat);
        var type = stat.IsLink ? FsEntryType.Link
            : stat.IsDirectory ? FsEntryType.Directory
            : stat.IsFile ? FsEntryType.File
            : FsEntryType.Other;

        // A folder that waits for a disk: empty, nothing mounted on it, and the system knows something goes there.
        var emptyMountPoint = stat.IsDirectory
            && IsEmpty(root)
            && (mount.Type == "autofs"
                || (!stat.IsMountRoot && !table.IsMountPoint(canonical) && IsInFstab(canonical)));

        return Task.FromResult(new SourceRootProbe(
            true, type, volume, new RootIdentity(volume.VolumeId, Identity(stat)), emptyMountPoint, Device(stat)));
    }

    public async IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(directory);
        await Task.CompletedTask.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        foreach (var entry in List(directory))
        {
            ct.ThrowIfCancellationRequested();
            yield return entry;
        }
    }

    public Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();

        if (path.Parent is not { } parent)
        {
            var rootStat = Lstat(path);
            return Task.FromResult(rootStat is null ? null : Entry(path.Name, path, rootStat, false, FsEntryAttributes.None));
        }

        using var folder = Native.TryOpen(null, Native.Text(parent.Value), Native.O_PATH | Native.O_DIRECTORY, 0, out var errno);
        if (folder is null)
            return errno is Native.ENOENT or Native.ENOTDIR ? Task.FromResult<FsEntry?>(null) : throw Native.Error(errno, parent.Value);

        var stat = Native.TryStat(folder, Native.Text(path.Name), out errno);
        if (stat is null)
            return errno == Native.ENOENT ? Task.FromResult<FsEntry?>(null) : throw Native.Error(errno, path.Value);

        var mounted = stat.IsMountRoot || Mounts().IsMountPoint(Join(Native.PathOf(folder), path.Name));
        return Task.FromResult<FsEntry?>(Entry(path.Name, path, stat, mounted, FsEntryAttributes.None));
    }

    public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();

        var stat = Lstat(path) ?? throw Native.Error(Native.ENOENT, path.Value);
        return Task.FromResult(Describe(Mounts().Holding(Canonical(path), stat.MountId), stat));
    }

    /// <summary>
    /// A btrfs subvolume nested below the mount point has no line of its own, and only its <c>st_dev</c> tells: nothing
    /// that lasts names it, so it gets no volume id and nothing under it is ever taken as deleted.
    /// </summary>
    private VolumeInfo Describe(Mount mount, Stat stat)
    {
        var volume = LinuxVolumes.Describe(mount, _options.ByUuidPath);
        return mount.Type == "btrfs" && Native.TryStat(null, Native.Text(mount.Point), out _)?.FileSystemDevice != stat.FileSystemDevice
            ? volume with { VolumeId = "" }
            : volume;
    }

    private static string Device(Stat stat) => string.Create(CultureInfo.InvariantCulture, $"{stat.FileSystemDevice.Major}:{stat.FileSystemDevice.Minor}");

    public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(Read(null, Native.Text(path.Value), path));
    }

    private static ReadHandle Read(SafeFileHandle? parent, byte[] name, LocalPath path)
    {
        // Non-blocking, so that opening a pipe does not wait for its other end.
        var handle = Native.TryOpen(
            parent, name, Native.O_RDONLY | Native.O_NOFOLLOW | Native.O_NONBLOCK, 0, out var errno);
        if (handle is null)
            throw errno == Native.ELOOP ? new UnsafePathException(path, UnsafePathReason.Link) : Native.Error(errno, path.Value);

        try
        {
            if (!Native.StatOf(handle, path.Value).IsFile)
                throw new IOException($"Not a regular file: {path}");

            // Only an advisory lock can be seen; file systems without them just allow the read.
            if (Native.FLock(handle, Native.LOCK_SH | Native.LOCK_NB) == 0)
            {
                // It was only a question: keeping it would make the owner's own exclusive lock fail during the backup.
                _ = Native.FLock(handle, Native.LOCK_UN);
            }
            else if (Marshal.GetLastPInvokeError() == Native.EWOULDBLOCK)
            {
                throw new FileLockedException(path);
            }

            return new ReadHandle(new FileStream(handle, FileAccess.Read));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ct.ThrowIfCancellationRequested();

        var handle = OpenFolder(null, Native.Text(root.Value), root);
        return Task.FromResult<DirectoryHandle>(Checked(handle, root));
    }

    public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct)
    {
        var folder = Own(parent);
        var bytes = Segment(name);
        ct.ThrowIfCancellationRequested();

        var path = folder.Path.Append(name);
        if (Native.MkdirAt(folder.Handle, bytes, 0x1ED /* 0755 */) != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            if (errno != Native.EEXIST)
                throw Native.Error(errno, path.Value);
        }

        var child = Checked(OpenFolder(folder.Handle, bytes, path), path);
        if (child.MountId != folder.MountId)
        {
            child.Handle.Dispose();
            throw new UnsafePathException(path, UnsafePathReason.Link);
        }

        return Task.FromResult<DirectoryHandle>(child);
    }

    public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct)
    {
        var folder = Own(dir);
        ct.ThrowIfCancellationRequested();

        var name = $".dc-restore-{RandomNumberGenerator.GetHexString(16, lowercase: true)}.tmp";
        var own = Native.Duplicate(folder.Handle, folder.Path.Value);
        var file = Native.TryOpen(
            own, Native.Text(name), Native.O_WRONLY | Native.O_CREAT | Native.O_EXCL | Native.O_NOFOLLOW, 0x1A4 /* 0644 */,
            out var errno);
        if (file is null)
        {
            own.Dispose();
            throw Native.Error(errno, folder.Path.Append(name).Value);
        }

        return Task.FromResult<WriteHandle>(new LinuxTemp(own, file, name));
    }

    public async Task CommitTempAsync(
        WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct)
    {
        var folder = Own(dir);
        var file = temp as LinuxTemp ?? throw new ArgumentException("Not a temporary of this file system.", nameof(temp));
        var target = Segment(name);
        ct.ThrowIfCancellationRequested();

        var shown = folder.Path.Append(name).Value;
        if (file.Content.CanWrite)
            await file.Content.FlushAsync(ct).ConfigureAwait(false);
        SetModifiedAt(file.File, mtime, shown);
        Native.Sync(file.File, shown);
        Move(file.Folder, Native.Text(file.TempName), folder.Handle, target, replace, shown);
        file.Committed = true;
        Native.Sync(folder.Handle, shown);
    }

    public Task<FsEntry?> StatAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        var folder = Own(dir);
        var bytes = Segment(name);
        ct.ThrowIfCancellationRequested();

        var path = folder.Path.Append(name);
        var stat = Native.TryStat(folder.Handle, bytes, out var errno);
        if (stat is null)
            return errno == Native.ENOENT ? Task.FromResult<FsEntry?>(null) : throw Native.Error(errno, path.Value);

        var mounted = stat.IsMountRoot || stat.MountId != folder.MountId
            || Mounts().IsMountPoint(Join(Native.PathOf(folder.Handle), name));
        return Task.FromResult<FsEntry?>(Entry(name, path, stat, mounted, FsEntryAttributes.None));
    }

    public Task<ReadHandle> OpenReadAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        var folder = Own(dir);
        var bytes = Segment(name);
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(Read(folder.Handle, bytes, folder.Path.Append(name)));
    }

    public Task RenameAsync(DirectoryHandle dir, string name, string newName, CancellationToken ct)
    {
        var folder = Own(dir);
        var source = Segment(name);
        var target = Segment(newName);
        ct.ThrowIfCancellationRequested();

        var shown = folder.Path.Append(newName).Value;
        Move(folder.Handle, source, folder.Handle, target, replace: false, shown);
        Native.Sync(folder.Handle, shown);
        return Task.CompletedTask;
    }

    public Task DeleteFileAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        var folder = Own(dir);
        var bytes = Segment(name);
        ct.ThrowIfCancellationRequested();

        if (Native.UnlinkAt(folder.Handle, bytes, 0) != 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            if (errno != Native.ENOENT)
                throw Native.Error(errno, folder.Path.Append(name).Value);
        }

        return Task.CompletedTask;
    }

    private void Move(
        SafeFileHandle fromFolder, byte[] source, SafeFileHandle folder, byte[] target, bool replace, string shown)
    {
        if (replace)
        {
            if (Native.RenameAt(fromFolder, source, folder, target) != 0)
                throw Failure(shown);
            return;
        }

        if (UseRenameNoReplace)
        {
            try
            {
                if (Native.RenameAt2(fromFolder, source, folder, target, 1 /* RENAME_NOREPLACE */) == 0)
                    return;
                if (Marshal.GetLastPInvokeError() is not (Native.EINVAL or Native.ENOSYS or Native.EOPNOTSUPP))
                    throw Failure(shown);
            }
            catch (EntryPointNotFoundException)
            {
                // Older C libraries: fall through.
            }
        }

        // A hard link fails if the name is taken, which makes it as safe as the flag above.
        if (Native.LinkAt(fromFolder, source, folder, target, 0) == 0)
        {
            _ = Native.UnlinkAt(fromFolder, source, 0);
            return;
        }

        if (Marshal.GetLastPInvokeError() is not (Native.EPERM or Native.ENOSYS or Native.EOPNOTSUPP))
            throw Failure(shown);

        // No hard links (FAT): take the name with an empty file of our own and rename over it.
        using (var placeholder = Native.TryOpen(
            folder, target, Native.O_WRONLY | Native.O_CREAT | Native.O_EXCL | Native.O_NOFOLLOW, 0x180 /* 0600 */, out var errno))
        {
            if (placeholder is null)
                throw Native.Error(errno, shown);
        }

        if (Native.RenameAt(fromFolder, source, folder, target) != 0)
        {
            var failure = Failure(shown);
            _ = Native.UnlinkAt(folder, target, 0);
            throw failure;
        }
    }

    private static Exception Failure(string shown) => Native.Error(Marshal.GetLastPInvokeError(), shown);

    private static void SetModifiedAt(SafeFileHandle file, DateTimeOffset mtime, string shown)
    {
        const long omit = (1 << 30) - 2; // UTIME_OMIT
        var ticks = (mtime - DateTimeOffset.UnixEpoch).Ticks;
        var seconds = Math.DivRem(ticks, TimeSpan.TicksPerSecond, out var rest);
        if (rest < 0)
        {
            seconds--;
            rest += TimeSpan.TicksPerSecond;
        }

        if (Native.FUtimens(file, [0, omit, seconds, rest * 100]) != 0)
            throw Failure(shown);
    }

    private static SafeFileHandle OpenFolder(SafeFileHandle? parent, byte[] name, LocalPath path)
    {
        var handle = Native.TryOpen(
            parent, name, Native.O_RDONLY | Native.O_DIRECTORY | Native.O_NOFOLLOW, 0, out var errno);
        if (handle is not null)
            return handle;

        if (errno is Native.ENOTDIR or Native.ELOOP)
        {
            var link = Native.TryStat(parent, name, out _) is { IsLink: true };
            throw new UnsafePathException(path, link ? UnsafePathReason.Link : UnsafePathReason.NotADirectory);
        }

        throw errno == Native.ENOENT ? new DirectoryNotFoundException($"No such folder: {path}") : Native.Error(errno, path.Value);
    }

    /// <summary>A destination folder someone else can write to could be swapped under our feet.</summary>
    private LinuxDirectory Checked(SafeFileHandle handle, LocalPath path)
    {
        var stat = Native.StatOf(handle, path.Value);
        var user = Native.GetEuid();
        var own = stat.Owner == user || stat.Owner == 0;
        if (!own || (WritableBySomeoneElse(handle, stat, user) && (stat.Mode & StickyBit) == 0))
        {
            handle.Dispose();
            throw new UnsafePathException(path, UnsafePathReason.WritableByOthers);
        }

        return new LinuxDirectory(handle, path, stat.MountId);
    }

    /// <summary>
    /// The private group of the user does not count, as the folders of a <c>umask 002</c> account are born writable by
    /// it. With an extended ACL the group bits are the mask of named users and groups, so they always count.
    /// </summary>
    private bool WritableBySomeoneElse(SafeFileHandle handle, Stat stat, uint user) =>
        (stat.Mode & WritableByOthers) != 0
        || ((stat.Mode & WritableByGroup) != 0
            && (Native.HasExtendedAcl(handle)
                || !PrivateGroup.Is(stat.Group, user, _options.PasswdPath, _options.GroupPath)));

    private List<FsEntry> List(LocalPath directory)
    {
        SafeFileHandle handle;
        try
        {
            handle = OpenFolder(null, Native.Text(directory.Value), directory);
        }
        catch (UnsafePathException e) when (e.Reason == UnsafePathReason.NotADirectory)
        {
            throw new DirectoryNotFoundException($"Not a folder: {directory}", e);
        }

        using (handle)
        {
            var canonical = Native.PathOf(handle);
            var table = Mounts();
            var entries = new List<FsEntry>();
            foreach (var bytes in Native.ReadNames(handle, directory.Value))
            {
                var stat = Native.TryStat(handle, bytes, out var errno);
                if (stat is null)
                {
                    if (errno == Native.ENOENT)
                        continue;
                    throw Native.Error(errno, directory.Value);
                }

                // Invalid bytes become U+FFFD; only the check tells that apart from a real U+FFFD.
                var raw = bytes.AsSpan(0, bytes.Length - 1);
                var name = Encoding.UTF8.GetString(raw);
                var decodable = System.Text.Unicode.Utf8.IsValid(raw);
                var mounted = stat.IsMountRoot || table.IsMountPoint(Join(canonical, name));
                var attributes = decodable ? FsEntryAttributes.None : FsEntryAttributes.UndecodableName;
                entries.Add(Entry(name, directory.Append(name), stat, mounted, attributes));
            }

            return entries;
        }
    }

    private static FsEntry Entry(string name, LocalPath path, Stat stat, bool mounted, FsEntryAttributes attributes)
    {
        // A mount point inside a folder is another tree: it is treated as a link.
        var type = mounted || stat.IsLink ? FsEntryType.Link
            : stat.IsDirectory ? FsEntryType.Directory
            : stat.IsFile ? FsEntryType.File
            : FsEntryType.Other;
        return new FsEntry(name, path, type, type == FsEntryType.File ? stat.Size : 0, stat.ModifiedAt, attributes, Identity(stat), Device(stat));
    }

    private static FileId Identity(Stat stat) => new(stat.Inode.ToString(CultureInfo.InvariantCulture));

    private static Stat? Lstat(LocalPath path)
    {
        var stat = Native.TryStat(null, Native.Text(path.Value), out var errno);
        return stat is not null || errno is Native.ENOENT or Native.ENOTDIR ? stat : throw Native.Error(errno, path.Value);
    }

    /// <summary>The path as mountinfo would write it: links of the folders above resolved, the last segment as it is.</summary>
    private static string Canonical(LocalPath path)
    {
        if (path.Parent is not { } parent)
            return path.Value;

        using var folder = Native.Open(null, Native.Text(parent.Value), Native.O_PATH | Native.O_DIRECTORY, 0, parent.Value);
        return Join(Native.PathOf(folder), path.Name);
    }

    private static string Join(string folder, string name) => folder == "/" ? "/" + name : folder + "/" + name;

    private MountTable Mounts() => MountTable.Read(_options.MountInfoPath);

    private static bool IsEmpty(LocalPath folder)
    {
        using var handle = OpenFolder(null, Native.Text(folder.Value), folder);
        return Native.ReadNames(handle, folder.Value).Count == 0;
    }

    private bool IsInFstab(string canonical) =>
        File.Exists(_options.FstabPath)
        && File.ReadLines(_options.FstabPath)
            .Select(line => line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            .Any(f => f.Length >= 3 && f[0][0] != '#' && MountTable.Unescape(f[1]).TrimEnd('/') == canonical);

    private byte[] Segment(string name)
    {
        // Text() also rejects lone surrogates with an ArgumentException.
        ArgumentNullException.ThrowIfNull(name);
        return Rules.IsValidName(name) ? Native.Text(name) : throw new ArgumentException($"Not a valid name: '{name}'.", nameof(name));
    }

    private static LinuxDirectory Own(DirectoryHandle handle) =>
        handle as LinuxDirectory ?? throw new ArgumentException("Not a folder of this file system.", nameof(handle));

    private sealed class LinuxDirectory(SafeFileHandle handle, LocalPath path, ulong mountId) : DirectoryHandle
    {
        public SafeFileHandle Handle => handle;

        public ulong MountId => mountId;

        public override LocalPath Path => path;

        public override ValueTask DisposeAsync()
        {
            handle.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class LinuxTemp(SafeFileHandle folder, SafeFileHandle file, string name) : WriteHandle
    {
        // The stream does not own the descriptor: the commit needs it even if the caller closed the stream.
        private readonly FileStream _content = new(new SafeFileHandle(file.DangerousGetHandle(), ownsHandle: false), FileAccess.Write);

        public SafeFileHandle Folder => folder;

        public SafeFileHandle File => file;

        public bool Committed { get; set; }

        public override string TempName => name;

        public override Stream Content => _content;

        public override async ValueTask DisposeAsync()
        {
            if (folder.IsClosed)
                return;

            try
            {
                await _content.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                if (!Committed)
                    _ = Native.UnlinkAt(folder, Native.Text(name), 0);
                file.Dispose();
                folder.Dispose();
            }
        }
    }
}
