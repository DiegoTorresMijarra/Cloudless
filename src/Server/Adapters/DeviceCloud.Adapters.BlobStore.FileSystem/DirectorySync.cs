using System.Runtime.InteropServices;

namespace DeviceCloud.Adapters.BlobStore.FileSystem;

/// <summary>fsync of a directory, so that a rename inside it survives a power failure. Linux and macOS only; a no-op elsewhere (Windows).</summary>
internal static partial class DirectorySync
{
    private const int ReadOnly = 0; // O_RDONLY is 0 on Linux and macOS; a directory can be opened read-only and fsynced.

    public static void TrySync(string directory)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        try
        {
            var fd = Open(directory, ReadOnly);
            if (fd < 0)
                return;
            try
            {
                _ = Fsync(fd);
            }
            finally
            {
                _ = Close(fd);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // libc not resolvable: the rename is still atomic, only its durability is not forced.
        }
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "fsync")]
    private static partial int Fsync(int fd);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int fd);
}
