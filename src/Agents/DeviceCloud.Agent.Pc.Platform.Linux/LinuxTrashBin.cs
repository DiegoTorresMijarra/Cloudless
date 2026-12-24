using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>Where the trash reads the user and the mounts from; tests point these elsewhere.</summary>
public sealed class LinuxTrashOptions
{
    public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    public string MountInfoPath { get; init; } = "/proc/self/mountinfo";

    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// FreeDesktop trash (agente-pc.md 9): the home trash for its own disk, the trash of the disk elsewhere. Files are renamed, never
/// copied; whatever cannot be done that way leaves the file where it was. Folders are not moved, as on Windows.
/// </summary>
public sealed class LinuxTrashBin(LinuxTrashOptions? options = null) : ITrashBin
{
    private const int StickyBit = 0x200;
    private const int WritableByOthers = 0x12; // 022
    private const int NameMax = 255;
    private const string InfoSuffix = ".trashinfo";

    private readonly LinuxTrashOptions _options = options ?? new();

    public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Move(path));
    }

    private TrashResult Move(LocalPath path)
    {
        if (path.Parent is not { } parentPath)
            return TrashResult.NotAvailable;

        // The folder that holds the file cannot be a link, as in LinuxFileSystem: what is moved is what was asked for.
        using var parent = Native.TryOpen(
            null, Native.Text(parentPath.Value), Native.O_PATH | Native.O_DIRECTORY | Native.O_NOFOLLOW, 0, out var errno);
        if (parent is null)
            return errno == Native.ENOENT ? throw Missing(path) : TrashResult.NotAvailable;

        var name = Native.Text(path.Name);
        var stat = Native.TryStat(parent, name, out errno);
        if (stat is null)
            return errno == Native.ENOENT ? throw Missing(path) : TrashResult.NotAvailable;
        if (stat.IsDirectory || stat.IsMountRoot)
            return TrashResult.NotAvailable;

        try
        {
            var folder = Native.StatOf(parent, parentPath.Value);
            using var trash = OpenTrash(parent, folder, path.Name);
            return trash is null ? TrashResult.NotAvailable : Store(trash, parent, name, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A FileNotFoundException here is about the trash, not about the file.
            return TrashResult.NotAvailable;
        }
    }

    private static FileNotFoundException Missing(LocalPath path) => new("Nothing to move to the trash.", path.Value);

    /// <summary>Null if there is no trash that can take a file of this folder without copying it.</summary>
    private Trash? OpenTrash(SafeFileHandle parent, Stat folder, string name)
    {
        // Canonical and as bytes: what the info file records.
        var original = Native.RawPathOf(parent);
        if (original[^1] != '/')
            original = [.. original, (byte)'/'];
        original = [.. original, .. Encoding.UTF8.GetBytes(name)];

        var data = _options.Variable("XDG_DATA_HOME") is { } value && Path.IsPathFullyQualified(value)
            ? value
            : Path.Combine(_options.Home, ".local/share");
        if (SameMount(Deepest(data), folder))
        {
            CreateMissing(data);
            using var share = Native.Open(null, Native.Text(data), Native.O_PATH | Native.O_DIRECTORY, 0, data);
            return SameMount(Native.StatOf(share, data), folder) ? Trash.Open(share, "Trash", folder, original) : null;
        }

        var top = MountTable.Read(_options.MountInfoPath).Holding(Native.PathOf(parent), folder.MountId).Point;
        using var root = Native.TryOpen(null, Native.Text(top), Native.O_PATH | Native.O_DIRECTORY | Native.O_NOFOLLOW, 0, out _);
        if (root is null || !SameMount(Native.StatOf(root, top), folder))
            return null;

        var prefix = Encoding.UTF8.GetBytes(top.TrimEnd('/') + "/");
        if (!original.AsSpan().StartsWith(prefix))
            return null;
        var relative = original[prefix.Length..];
        var user = Native.GetEuid().ToString(CultureInfo.InvariantCulture);

        // The shared $topdir/.Trash only counts if it is a real folder where nobody can rename the folder of another.
        using (var shared = Native.TryOpen(
            root, Native.Text(".Trash"), Native.O_PATH | Native.O_DIRECTORY | Native.O_NOFOLLOW, 0, out _))
        {
            if (shared is not null
                && (Native.StatOf(shared, top).Mode & StickyBit) != 0
                && Trash.Open(shared, user, folder, relative) is { } own)
            {
                return own;
            }
        }

        return Trash.Open(root, ".Trash-" + user, folder, relative);
    }

    // Not PrivateFiles.EnsureFolder: the folders that hold the trash are the user's, their permissions stay.
    private static void CreateMissing(string folder)
    {
        if (Directory.Exists(folder))
            return;
        if (Path.GetDirectoryName(folder) is { } above)
            CreateMissing(above);
        if (Native.MkdirAt(Native.WorkingDirectory, Native.Text(folder), PrivateFiles.FolderMode) != 0
            && Marshal.GetLastPInvokeError() != Native.EEXIST)
        {
            throw Native.Error(Marshal.GetLastPInvokeError(), folder);
        }
    }

    private static bool SameMount(Stat one, Stat other) => one.MountId == other.MountId && one.Device == other.Device;

    private static Stat Deepest(string path)
    {
        while (true)
        {
            var stat = Native.TryStat(null, Native.Text(path), out var errno, flags: 0);
            if (stat is not null)
                return stat;
            path = errno == Native.ENOENT && Path.GetDirectoryName(path) is { } above ? above : throw Native.Error(errno, path);
        }
    }

    private TrashResult Store(Trash trash, SafeFileHandle parent, byte[] name, LocalPath path)
    {
        var content = Encoding.ASCII.GetBytes(
            $"[Trash Info]\nPath={Encode(trash.RecordedPath)}\nDeletionDate="
            + _options.Time.GetLocalNow().ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + "\n");

        for (var attempt = 1; attempt <= 10_000; attempt++)
        {
            var target = Candidate(path.Name, attempt);
            var infoName = Native.Text(target + InfoSuffix);
            // The info file, created exclusively, reserves the name.
            var info = Native.TryOpen(
                trash.Info, infoName, Native.O_WRONLY | Native.O_CREAT | Native.O_EXCL | Native.O_NOFOLLOW,
                PrivateFiles.FileMode, out var errno);
            if (info is null)
            {
                if (errno == Native.EEXIST)
                    continue;
                return TrashResult.NotAvailable;
            }

            var moved = false;
            try
            {
                using (info)
                {
                    RandomAccess.Write(info, content, 0);
                    Native.Sync(info, path.Value);
                }

                var bytes = Native.Text(target);
                if (Native.TryStat(trash.Files, bytes, out errno) is not null)
                    continue;
                if (errno != Native.ENOENT)
                    return TrashResult.NotAvailable;

                errno = Rename(parent, name, trash.Files, bytes);
                if (errno == Native.EEXIST)
                    continue;
                if (errno != 0)
                {
                    return errno == Native.ENOENT && Native.TryStat(parent, name, out _) is null
                        ? throw Missing(path)
                        : TrashResult.NotAvailable;
                }

                moved = true;
                return TrashResult.Moved;
            }
            finally
            {
                if (!moved)
                    _ = Native.UnlinkAt(trash.Info, infoName, 0);
            }
        }

        return TrashResult.NotAvailable;
    }

    /// <summary>Renames without overwriting; 0 or the error number.</summary>
    private static int Rename(SafeFileHandle from, byte[] name, SafeFileHandle to, byte[] target)
    {
        try
        {
            if (Native.RenameAt2(from, name, to, target, 1 /* RENAME_NOREPLACE */) == 0)
                return 0;
            var failure = Marshal.GetLastPInvokeError();
            if (failure is not (Native.EINVAL or Native.ENOSYS or Native.EOPNOTSUPP))
                return failure;
        }
        catch (EntryPointNotFoundException)
        {
            // Older C libraries: fall through.
        }

        // A hard link fails if the name is taken, which makes it as safe as the flag above.
        if (Native.LinkAt(from, name, to, target, 0) == 0)
        {
            if (Native.UnlinkAt(from, name, 0) == 0)
                return 0;
            var failure = Marshal.GetLastPInvokeError();
            _ = Native.UnlinkAt(to, target, 0);
            return failure;
        }

        var error = Marshal.GetLastPInvokeError();
        if (error is not (Native.EPERM or Native.ENOSYS or Native.EOPNOTSUPP))
            return error;

        // No hard links: the caller holds the name with its info file and found it free.
        return Native.RenameAt(from, name, to, target) == 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    // "name.ext", "name.2.ext"...; shortened, between characters, so that the info file still fits.
    private static string Candidate(string name, int attempt)
    {
        var extension = Path.GetExtension(name);
        if (extension.Length == name.Length || Encoding.UTF8.GetByteCount(extension) > 32)
            extension = "";
        var stem = name[..^extension.Length];
        var tail = (attempt == 1 ? "" : "." + attempt.ToString(CultureInfo.InvariantCulture)) + extension;
        var room = NameMax - InfoSuffix.Length - Encoding.UTF8.GetByteCount(tail);
        while (Encoding.UTF8.GetByteCount(stem) > room)
            stem = stem[..^(char.IsLowSurrogate(stem[^1]) ? 2 : 1)];
        return stem + tail;
    }

    private static string Encode(byte[] path)
    {
        var text = new StringBuilder(path.Length);
        foreach (var b in path)
        {
            if (char.IsAsciiLetterOrDigit((char)b) || "-_.~/".Contains((char)b, StringComparison.Ordinal))
                text.Append((char)b);
            else
                text.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    /// <summary>The <c>files</c> and <c>info</c> folders of a trash, and the path its info files record.</summary>
    private sealed class Trash(SafeFileHandle files, SafeFileHandle info, byte[] recordedPath) : IDisposable
    {
        public SafeFileHandle Files => files;

        public SafeFileHandle Info => info;

        public byte[] RecordedPath => recordedPath;

        /// <summary>Null unless the three folders are, or can be made, private real folders on the disk of the file.</summary>
        public static Trash? Open(SafeFileHandle above, string name, Stat folder, byte[] recordedPath)
        {
            using var root = Private(above, name, folder);
            if (root is null)
                return null;

            var files = Private(root, "files", folder);
            var info = files is null ? null : Private(root, "info", folder);
            if (files is not null && info is not null)
                return new Trash(files, info, recordedPath);
            files?.Dispose();
            return null;
        }

        public void Dispose()
        {
            files.Dispose();
            info.Dispose();
        }

        private static SafeFileHandle? Private(SafeFileHandle above, string name, Stat folder)
        {
            var bytes = Native.Text(name);
            var created = Native.MkdirAt(above, bytes, PrivateFiles.FolderMode) == 0;
            if (!created && Marshal.GetLastPInvokeError() != Native.EEXIST)
                return null;

            // Never through a link.
            var handle = Native.TryOpen(above, bytes, Native.O_RDONLY | Native.O_DIRECTORY | Native.O_NOFOLLOW, 0, out _);
            if (handle is null)
                return null;

            // The umask may have taken bits away from what was just made.
            if (created)
                _ = Native.FChmod(handle, PrivateFiles.FolderMode);
            var stat = Native.StatOf(handle, name);
            if (stat.Owner == Native.GetEuid() && (stat.Mode & WritableByOthers) == 0 && SameMount(stat, folder))
                return handle;
            handle.Dispose();
            return null;
        }
    }
}
