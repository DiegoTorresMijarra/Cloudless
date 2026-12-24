using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>
/// The Recycle Bin of the volume, where there is one. The shell deletes for good, without saying so, when the
/// bin is off or the file does not fit: a hard link keeps the content until the bin is seen to hold it.
/// </summary>
public sealed class WindowsTrashBin : ITrashBin
{
    /// <summary>What sends the file to the bin; tests replace it with a shell that just deletes.</summary>
    internal Action<LocalPath> Shell { get; set; } = Recycle;

    public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Move(path));
    }

    private TrashResult Move(LocalPath path)
    {
        if (Directory.Exists(path.Value))
            return TrashResult.NotAvailable; // a folder cannot be held by a hard link
        if (!File.Exists(path.Value))
            throw new FileNotFoundException($"There is nothing to move to the Recycle Bin: {path}");

        // Shares, removable and mapped drives delete for good.
        var root = Path.GetPathRoot(path.Value);
        if (root is not [_, ':', '\\'] || new DriveInfo(root).DriveType != DriveType.Fixed)
            return TrashResult.NotAvailable;

        var original = new LocalPath(LongName(path));
        using var identity = WindowsIdentity.GetCurrent();
        var bin = Path.Combine(root, "$Recycle.Bin", identity.User!.Value);
        var before = Records(bin).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var guard = $"{original.Value}.dc-replaced-{stamp}-{RandomNumberGenerator.GetHexString(4, lowercase: true)}";
        if (!Native.CreateHardLinkW(WindowsPaths.Extended(guard), WindowsPaths.Extended(original.Value), 0))
            return TrashResult.NotAvailable; // without hard links nothing can be guaranteed

        string? record = null;
        try
        {
            Shell(original);
        }
        finally
        {
            // Whatever happened, the file must end in the bin or at its place.
            var gone = !File.Exists(original.Value);
            record = gone ? Find(bin, before, original) : null;
            if (gone && record is null)
                File.Move(guard, original.Value);
            else
                DeleteGuard(guard, record);
        }

        return record is null ? TrashResult.NotAvailable : TrashResult.Moved;
    }

    private static void Recycle(LocalPath path)
    {
        // The result is not trusted: the caller looks at where the file ended.
        unsafe
        {
            fixed (char* from = WindowsShell.PathList(path))
            {
                var operation = new Native.FileOperation
                {
                    Function = Native.OperationDelete,
                    From = (nint)from,
                    Flags = Native.AllowUndo | Native.NoConfirmation | Native.Silent | Native.NoErrorUi,
                };
                _ = Native.SHFileOperationW(ref operation);
            }
        }
    }

    private static IEnumerable<string> Records(string bin) =>
        Directory.Exists(bin) ? Directory.EnumerateFiles(bin, "$I*") : [];

    /// <summary>The new record of the bin that names <paramref name="original"/>.</summary>
    private static string? Find(string bin, HashSet<string> before, LocalPath original) =>
        Records(bin).FirstOrDefault(record => !before.Contains(record)
            && string.Equals(RecordedPath(record), original.Value, StringComparison.OrdinalIgnoreCase));

    private static string? RecordedPath(string record)
    {
        try
        {
            return WindowsShell.RecycledPath(File.ReadAllBytes(record));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // purged or still being written by someone else
        }
    }

    private static void DeleteGuard(string guard, string? record)
    {
        var attributes = File.GetAttributes(guard);
        if (!attributes.HasFlag(FileAttributes.ReadOnly))
        {
            File.Delete(guard);
            return;
        }

        // Read-only is of the file, not of the link: it goes back to the one in the bin.
        File.SetAttributes(guard, attributes & ~FileAttributes.ReadOnly);
        File.Delete(guard);
        if (record is not null)
        {
            var name = Path.GetFileName(record);
            File.SetAttributes(Path.Combine(Path.GetDirectoryName(record)!, "$R" + name[2..]), attributes);
        }
    }

    private static string LongName(LocalPath path)
    {
        var buffer = new char[32768];
        var length = Native.GetLongPathNameW(WindowsPaths.Extended(path.Value), buffer, (uint)buffer.Length);
        if (length == 0 || length >= buffer.Length)
            throw Native.Error(Marshal.GetLastPInvokeError(), path);

        var result = new string(buffer, 0, (int)length);
        return result.StartsWith(@"\\?\", StringComparison.Ordinal) ? result[4..] : result;
    }
}
