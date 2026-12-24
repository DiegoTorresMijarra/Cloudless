using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>The few system calls .NET does not offer. File names travel as bytes: Linux names need not be text.</summary>
internal static partial class Native
{
    public const int ENOENT = 2, EWOULDBLOCK = 11, EACCES = 13, EPERM = 1, EEXIST = 17, ENOTDIR = 20, EINVAL = 22,
        ENOSYS = 38, ELOOP = 40, ENODATA = 61, EOPNOTSUPP = 95;

    public const int O_RDONLY = 0, O_WRONLY = 1, O_RDWR = 2, O_CREAT = 0x40, O_EXCL = 0x80, O_NONBLOCK = 0x800,
        O_CLOEXEC = 0x80000, O_PATH = 0x200000, O_APPEND = 0x400;

    public const int AT_SYMLINK_NOFOLLOW = 0x100, AT_NO_AUTOMOUNT = 0x800, AT_EMPTY_PATH = 0x1000;

    public const int LOCK_SH = 1, LOCK_EX = 2, LOCK_NB = 4, LOCK_UN = 8;

    private const int F_DUPFD_CLOEXEC = 1030;
    private const uint STATX_BASIC_STATS = 0x7ff, STATX_MNT_ID = 0x1000;
    private const ulong STATX_ATTR_MOUNT_ROOT = 0x2000;

    // These two differ between x64 and arm64.
    public static readonly int O_DIRECTORY = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x4000 : 0x10000;
    public static readonly int O_NOFOLLOW = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000;

    private static readonly UTF8Encoding Strict = new(false, true);
    /// <summary>AT_FDCWD: an absolute path ignores it anyway.</summary>
    public static readonly SafeFileHandle WorkingDirectory = new(-100, ownsHandle: false);

    /// <summary>NUL-terminated bytes of a name or path. ArgumentException if the string is not valid text.</summary>
    public static byte[] Text(string value)
    {
        var bytes = new byte[Strict.GetByteCount(value) + 1];
        Strict.GetBytes(value, bytes);
        return bytes;
    }

    public static Exception Error(int errno, string path)
    {
        var message = $"{Marshal.GetPInvokeErrorMessage(errno)}: {path}";
        return errno switch
        {
            EACCES or EPERM => new UnauthorizedAccessException(message),
            ENOENT => new FileNotFoundException(message, path),
            _ => new IOException(message, errno),
        };
    }

    /// <summary>Null with the error number if the call fails.</summary>
    public static SafeFileHandle? TryOpen(SafeFileHandle? directory, byte[] path, int flags, int mode, out int errno)
    {
        var fd = OpenAt(directory ?? WorkingDirectory, path, flags | O_CLOEXEC, mode);
        errno = fd < 0 ? Marshal.GetLastPInvokeError() : 0;
        return fd < 0 ? null : new SafeFileHandle(fd, ownsHandle: true);
    }

    public static SafeFileHandle Open(SafeFileHandle? directory, byte[] path, int flags, int mode, string shown) =>
        TryOpen(directory, path, flags, mode, out var errno) ?? throw Error(errno, shown);

    public static SafeFileHandle Duplicate(SafeFileHandle handle, string shown)
    {
        var fd = Fcntl(handle, F_DUPFD_CLOEXEC, 0);
        return fd < 0 ? throw Error(Marshal.GetLastPInvokeError(), shown) : new SafeFileHandle(fd, ownsHandle: true);
    }

    /// <summary>lstat unless <paramref name="flags"/> say otherwise.</summary>
    public static Stat? TryStat(SafeFileHandle? directory, byte[] name, out int errno, int flags = AT_SYMLINK_NOFOLLOW)
    {
        Span<byte> buffer = stackalloc byte[256];
        if (StatX(directory ?? WorkingDirectory, name, flags | AT_NO_AUTOMOUNT, STATX_BASIC_STATS | STATX_MNT_ID, buffer) != 0)
        {
            errno = Marshal.GetLastPInvokeError();
            return null;
        }

        errno = 0;
        var seconds = BinaryPrimitives.ReadInt64LittleEndian(buffer[112..]);
        var nanoseconds = BinaryPrimitives.ReadUInt32LittleEndian(buffer[120..]);
        return new Stat(
            BinaryPrimitives.ReadUInt16LittleEndian(buffer[28..]),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[20..]),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[24..]),
            BinaryPrimitives.ReadUInt64LittleEndian(buffer[32..]),
            (long)BinaryPrimitives.ReadUInt64LittleEndian(buffer[40..]),
            DateTimeOffset.UnixEpoch.AddTicks((seconds * TimeSpan.TicksPerSecond) + (nanoseconds / 100)),
            (BinaryPrimitives.ReadUInt64LittleEndian(buffer[8..]) & STATX_ATTR_MOUNT_ROOT) != 0,
            BinaryPrimitives.ReadUInt64LittleEndian(buffer[144..]),
            (BinaryPrimitives.ReadUInt32LittleEndian(buffer[128..]), BinaryPrimitives.ReadUInt32LittleEndian(buffer[132..])),
            (BinaryPrimitives.ReadUInt32LittleEndian(buffer[136..]), BinaryPrimitives.ReadUInt32LittleEndian(buffer[140..])));
    }

    public static Stat StatOf(SafeFileHandle handle, string shown) =>
        TryStat(handle, [0], out var errno, AT_EMPTY_PATH) ?? throw Error(errno, shown);

    /// <summary>The canonical path of an open descriptor, free of links.</summary>
    public static string PathOf(SafeFileHandle handle) =>
        new FileInfo($"/proc/self/fd/{handle.DangerousGetHandle()}").LinkTarget
        ?? throw new IOException("Cannot resolve an open folder.");

    /// <summary>Like <see cref="PathOf"/>, as bytes without a NUL: Linux names need not be text.</summary>
    public static byte[] RawPathOf(SafeFileHandle handle)
    {
        var buffer = new byte[4096];
        var length = ReadLink(Text($"/proc/self/fd/{handle.DangerousGetHandle()}"), buffer, buffer.Length);
        return length > 0 && length < buffer.Length
            ? buffer[..(int)length]
            : throw new IOException("Cannot resolve an open folder.");
    }

    /// <summary>Names of an open folder, as bytes with their NUL, without "." and "..".</summary>
    public static unsafe List<byte[]> ReadNames(SafeFileHandle directory, string shown)
    {
        // closedir closes the descriptor it was given, so it gets its own.
        var copy = Duplicate(directory, shown);
        var stream = FdOpenDir(copy);
        if (stream == 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            copy.Dispose();
            throw Error(errno, shown);
        }

        copy.SetHandleAsInvalid();
        try
        {
            var names = new List<byte[]>();
            while (true)
            {
                var entry = ReadDir(stream);
                if (entry == null)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    return errno == 0 ? names : throw Error(errno, shown);
                }

                // struct dirent64: d_name starts at byte 19.
                var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(entry + 19);
                if (name.SequenceEqual("."u8) || name.SequenceEqual(".."u8))
                    continue;
                var bytes = new byte[name.Length + 1];
                name.CopyTo(bytes);
                names.Add(bytes);
            }
        }
        finally
        {
            _ = CloseDir(stream);
        }
    }

    /// <summary>
    /// Whether the folder has an ACL beyond its mode bits, which is when the group bits are its mask. A query that fails
    /// for any reason other than "there is none" counts as one.
    /// </summary>
    public static bool HasExtendedAcl(SafeFileHandle handle) =>
        FGetXattr(handle, "system.posix_acl_access", 0, 0) >= 0
        || Marshal.GetLastPInvokeError() is not (ENODATA or EOPNOTSUPP);

    public static void Sync(SafeFileHandle handle, string shown)
    {
        if (FSync(handle) != 0)
            throw Error(Marshal.GetLastPInvokeError(), shown);
    }

    [LibraryImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static partial int OpenAt(SafeFileHandle directory, byte[] path, int flags, int mode);

    [LibraryImport("libc", EntryPoint = "readlink", SetLastError = true)]
    private static partial nint ReadLink(byte[] path, byte[] buffer, nint size);

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static partial int StatX(SafeFileHandle directory, byte[] path, int flags, uint mask, Span<byte> buffer);

    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int Fcntl(SafeFileHandle handle, int command, int argument);

    [LibraryImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
    private static partial nint FdOpenDir(SafeFileHandle handle);

    [LibraryImport("libc", EntryPoint = "readdir64", SetLastError = true)]
    private static unsafe partial byte* ReadDir(nint stream);

    [LibraryImport("libc", EntryPoint = "closedir")]
    private static partial int CloseDir(nint stream);

    [LibraryImport("libc", EntryPoint = "fgetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint FGetXattr(SafeFileHandle handle, string name, nint value, nint size);

    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static partial int FSync(SafeFileHandle handle);

    [LibraryImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    public static partial int MkdirAt(SafeFileHandle directory, byte[] path, int mode);

    [LibraryImport("libc", EntryPoint = "fchmod", SetLastError = true)]
    public static partial int FChmod(SafeFileHandle handle, int mode);

    [LibraryImport("libc", EntryPoint = "futimens", SetLastError = true)]
    public static partial int FUtimens(SafeFileHandle handle, ReadOnlySpan<long> times);

    [LibraryImport("libc", EntryPoint = "renameat", SetLastError = true)]
    public static partial int RenameAt(SafeFileHandle from, byte[] fromName, SafeFileHandle to, byte[] toName);

    [LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    public static partial int RenameAt2(SafeFileHandle from, byte[] fromName, SafeFileHandle to, byte[] toName, uint flags);

    [LibraryImport("libc", EntryPoint = "linkat", SetLastError = true)]
    public static partial int LinkAt(SafeFileHandle from, byte[] fromName, SafeFileHandle to, byte[] toName, int flags);

    [LibraryImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    public static partial int UnlinkAt(SafeFileHandle directory, byte[] name, int flags);

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    public static partial int FLock(SafeFileHandle handle, int operation);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    public static partial uint GetEuid();

    [LibraryImport("libc", EntryPoint = "setpriority")]
    public static partial int SetPriority(int which, int who, int priority);

    [LibraryImport("libc", EntryPoint = "syscall")]
    public static partial long Syscall(long number, long first, long second, long third);
}

/// <summary>
/// What <c>statx</c> says about a path. <c>Device</c> is the device a device node stands for (<c>st_rdev</c>);
/// <c>FileSystemDevice</c> is the one the entry lives on (<c>st_dev</c>).
/// </summary>
internal sealed record Stat(
    int Mode, uint Owner, uint Group, ulong Inode, long Size, DateTimeOffset ModifiedAt, bool IsMountRoot, ulong MountId,
    (uint Major, uint Minor) Device, (uint Major, uint Minor) FileSystemDevice)
{
    private const int TypeMask = 0xF000;

    public bool IsDirectory => (Mode & TypeMask) == 0x4000;

    public bool IsFile => (Mode & TypeMask) == 0x8000;

    public bool IsLink => (Mode & TypeMask) == 0xA000;

    public bool IsBlockDevice => (Mode & TypeMask) == 0x6000;
}
