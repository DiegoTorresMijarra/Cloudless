using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>Windows disks (agente-pc.md 2.4 and 9): nothing below the path that was asked for is ever followed.</summary>
public sealed class WindowsFileSystem : IFileSystem
{
    public PathRules Rules => PathRules.Windows;

    public Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ct.ThrowIfCancellationRequested();

        // Network roots are told apart without touching the network (Q100).
        if (IsNetwork(root))
            return Task.FromResult(new SourceRootProbe(true, FsEntryType.Directory, NetworkVolume, null, false));

        using var handle = TryOpen(root, Native.ReadAttributes, Native.ShareAll, out var error);
        if (handle is null)
        {
            // No such path, or a removable drive with nothing in it.
            return error is Native.FileNotFound or Native.PathNotFound or Native.NotReady or Native.NoMediaInDrive
                    or Native.InvalidName or Native.BadNetPath or Native.BadNetName
                ? Task.FromResult(new SourceRootProbe(false, null, null, null, false))
                : throw Native.Error(error, root);
        }

        var information = Information(handle, root);
        var volume = Volume(root);
        return Task.FromResult(new SourceRootProbe(
            true, Type(handle, information, root), volume, new RootIdentity(volume.VolumeId, Identity(information)), false));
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

        // Asking for attributes only never downloads a cloud file and is not stopped by the share mode of others.
        using var handle = TryOpen(path, Native.ReadAttributes, Native.ShareAll, out var error);
        if (handle is null)
        {
            return error is Native.FileNotFound or Native.PathNotFound or Native.Directory
                ? Task.FromResult<FsEntry?>(null)
                : throw Native.Error(error, path);
        }

        var information = Information(handle, path);
        var type = Type(handle, information, path);
        var size = type == FsEntryType.File ? (long)(((ulong)information.SizeHigh << 32) | information.SizeLow) : 0;
        var written = (long)(((ulong)information.WriteHigh << 32) | information.WriteLow);
        return Task.FromResult<FsEntry?>(new FsEntry(
            path.Name, path, type, size, Time(written), WindowsAttributes.Flags(information.Attributes, path.Name),
            Identity(information)));
    }

    public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();

        if (IsNetwork(path))
            return Task.FromResult(NetworkVolume);

        using var handle = Open(path, Native.ReadAttributes, Native.ShareAll);
        return Task.FromResult(Volume(path));
    }

    public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();

        // The owner keeps every right over the file while it is read; a file opened exclusively fails here.
        var handle = Open(path, Native.GenericRead, Native.ShareAll, Native.SequentialScan);
        try
        {
            var information = Information(handle, path);
            var type = Type(handle, information, path);
            if (type == FsEntryType.Link)
                throw new UnsafePathException(path, UnsafePathReason.Link);
            if (type != FsEntryType.File)
                throw new IOException($"Not a regular file: {path}");

            if ((information.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
            {
                if (WindowsAttributes.Flags(information.Attributes, path.Name).HasFlag(FsEntryAttributes.CloudPlaceholder))
                    throw new IOException($"The content is only in the cloud: {path}");

                // The content of a deduplicated or compressed file is served when the reparse point is not asked for.
                handle.Dispose();
                handle = Native.CreateFile(
                    WindowsPaths.Extended(path.Value), Native.GenericRead, Native.ShareAll, 0, Native.OpenExisting,
                    Native.SequentialScan, 0);
                if (handle.IsInvalid)
                    throw Native.Error(Marshal.GetLastPInvokeError(), path);
            }

            return Task.FromResult(new ReadHandle(new FileStream(handle, FileAccess.Read)));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    // Delete is shared so that the folder can be renamed meanwhile: every write is relative to the handle, not to the path.
    public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ct.ThrowIfCancellationRequested();

        var handle = Open(root, DirectoryAccess, Native.ShareAll);
        return Task.FromResult<DirectoryHandle>(Checked(handle, root));
    }

    public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct)
    {
        var folder = Own(parent);
        Validate(name);
        ct.ThrowIfCancellationRequested();

        var path = folder.Path.Append(name);
        var handle = OpenRelative(
            folder.Handle, name, DirectoryAccess, Native.ShareAll, Native.FileOpenIf,
            Native.DirectoryFile | Native.SynchronousIoNonAlert | Native.OpenReparsePoint, out var error);
        if (handle is not null)
            return Task.FromResult<DirectoryHandle>(Checked(handle, path));

        // Something that is not a folder has the name: find out whether it is a link.
        using var other = OpenRelative(
            folder.Handle, name, Native.ReadAttributes | Native.Synchronize, Native.ShareAll, Native.FileOpen,
            Native.SynchronousIoNonAlert | Native.OpenReparsePoint, out _);
        if (other is null)
            throw Native.Error(error, path);

        // A real folder that could not be opened fails with its own error.
        throw Type(other, Information(other, path), path) switch
        {
            FsEntryType.Link => new UnsafePathException(path, UnsafePathReason.Link),
            FsEntryType.Directory => Native.Error(error, path),
            _ => new UnsafePathException(path, UnsafePathReason.NotADirectory),
        };
    }

    public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct)
    {
        var folder = Own(dir);
        ct.ThrowIfCancellationRequested();

        var name = $".dc-restore-{RandomNumberGenerator.GetHexString(16, lowercase: true)}.tmp";
        var file = OpenRelative(
            folder.Handle, name, Native.GenericWrite | Native.Delete | Native.ReadAttributes | Native.Synchronize,
            Native.ShareRead, Native.FileCreate, Native.NonDirectoryFile | Native.SynchronousIoNonAlert, out var error)
            ?? throw Native.Error(error, folder.Path.Append(name));
        return Task.FromResult<WriteHandle>(new WindowsTemp(file, name));
    }

    public async Task CommitTempAsync(
        WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct)
    {
        var folder = Own(dir);
        var file = temp as WindowsTemp ?? throw new ArgumentException("Not a temporary of this file system.", nameof(temp));
        Validate(name);
        ct.ThrowIfCancellationRequested();

        var target = folder.Path.Append(name);
        if (file.Content.CanWrite)
            await file.Content.FlushAsync(ct).ConfigureAwait(false);
        var written = mtime.UtcDateTime.ToFileTimeUtc();
        if (!Native.SetFileTime(file.File, 0, 0, written) || !Native.FlushFileBuffers(file.File))
            throw Native.Error(Marshal.GetLastPInvokeError(), target);

        Rename(file.File, folder.Handle, name, replace, target);
        file.Committed = true;
    }

    public Task<FsEntry?> StatAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        var folder = Own(dir);
        Validate(name);
        ct.ThrowIfCancellationRequested();

        var path = folder.Path.Append(name);
        using var handle = OpenChild(folder, name, Native.ReadAttributes, out var error);
        if (handle is null)
        {
            return error is Native.FileNotFound or Native.PathNotFound
                ? Task.FromResult<FsEntry?>(null)
                : throw Native.Error(error, path);
        }

        var information = Information(handle, path);
        var type = Type(handle, information, path);
        var size = type == FsEntryType.File ? (long)(((ulong)information.SizeHigh << 32) | information.SizeLow) : 0;
        var written = (long)(((ulong)information.WriteHigh << 32) | information.WriteLow);
        return Task.FromResult<FsEntry?>(new FsEntry(
            name, path, type, size, Time(written), WindowsAttributes.Flags(information.Attributes, name),
            Identity(information)));
    }

    public Task<ReadHandle> OpenReadAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        var folder = Own(dir);
        Validate(name);
        ct.ThrowIfCancellationRequested();

        var path = folder.Path.Append(name);
        var handle = OpenChild(folder, name, Native.GenericRead, out var error) ?? throw Native.Error(error, path);
        try
        {
            var information = Information(handle, path);
            var type = Type(handle, information, path);
            if (type == FsEntryType.Link)
                throw new UnsafePathException(path, UnsafePathReason.Link);
            if (type != FsEntryType.File)
                throw new IOException($"Not a regular file: {path}");

            if ((information.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
            {
                if (WindowsAttributes.Flags(information.Attributes, name).HasFlag(FsEntryAttributes.CloudPlaceholder))
                    throw new IOException($"The content is only in the cloud: {path}");

                // The content of a deduplicated or compressed file is served when the reparse point is not asked for.
                handle.Dispose();
                handle = OpenRelative(
                    folder.Handle, name, Native.GenericRead | Native.Synchronize, Native.ShareAll, Native.FileOpen,
                    Native.NonDirectoryFile | Native.SynchronousIoNonAlert, out error) ?? throw Native.Error(error, path);
            }

            return Task.FromResult(new ReadHandle(new FileStream(handle, FileAccess.Read)));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public Task RenameAsync(DirectoryHandle dir, string name, string newName, CancellationToken ct)
    {
        var folder = Own(dir);
        Validate(name);
        Validate(newName);
        ct.ThrowIfCancellationRequested();

        using var handle = OpenChild(folder, name, Native.Delete | Native.ReadAttributes, out var error)
            ?? throw Native.Error(error, folder.Path.Append(name));
        Rename(handle, folder.Handle, newName, replace: false, folder.Path.Append(newName));
        return Task.CompletedTask;
    }

    public unsafe Task DeleteFileAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        var folder = Own(dir);
        Validate(name);
        ct.ThrowIfCancellationRequested();

        var path = folder.Path.Append(name);
        using var handle = OpenChild(folder, name, Native.Delete | Native.ReadAttributes, out var error);
        if (handle is null)
        {
            return error is Native.FileNotFound or Native.PathNotFound
                ? Task.CompletedTask
                : throw Native.Error(error, path);
        }

        if (Type(handle, Information(handle, path), path) == FsEntryType.Directory)
            throw new IOException($"Not a file: {path}");

        byte delete = 1;
        return Native.SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, &delete, 1)
            ? Task.CompletedTask
            : throw Native.Error(Marshal.GetLastPInvokeError(), path);
    }

    /// <summary>The entry itself, whatever it is: a reparse point is not followed.</summary>
    private static SafeFileHandle? OpenChild(WindowsDirectory folder, string name, uint access, out int error) =>
        OpenRelative(
            folder.Handle, name, access | Native.Synchronize, Native.ShareAll, Native.FileOpen,
            Native.SynchronousIoNonAlert | Native.OpenReparsePoint, out error);

    private const uint DirectoryAccess = Native.ListDirectory | Native.AddFile | Native.AddSubdirectory | Native.Traverse
        | Native.ReadAttributes | Native.ReadControl | Native.Synchronize;

    private static VolumeInfo NetworkVolume => new("network", "network", IsNetwork: true, FileIdentityStable: false);

    private static bool IsNetwork(LocalPath path) =>
        WindowsPaths.IsUnc(path.Value)
        || (path.Value.Length >= 3 && Native.GetDriveType(path.Value[..3]) == Native.DriveRemote);

    private static SafeFileHandle? TryOpen(LocalPath path, uint access, uint share, out int error, uint flags = 0)
    {
        var handle = Native.CreateFile(
            WindowsPaths.Extended(path.Value), access, share, 0, Native.OpenExisting,
            Native.BackupSemantics | Native.OpenReparsePoint | flags, 0);
        error = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        if (!handle.IsInvalid)
            return handle;

        handle.Dispose();
        return null;
    }

    private static SafeFileHandle Open(LocalPath path, uint access, uint share, uint flags = 0) =>
        TryOpen(path, access, share, out var error, flags) ?? throw Native.Error(error, path);

    private static unsafe SafeFileHandle? OpenRelative(
        SafeFileHandle folder, string name, uint access, uint share, uint disposition, uint options, out int error)
    {
        var added = false;
        try
        {
            folder.DangerousAddRef(ref added);
            fixed (char* chars = name)
            {
                var text = new Native.UnicodeString
                {
                    Length = (ushort)(name.Length * 2),
                    MaximumLength = (ushort)(name.Length * 2),
                    Buffer = (nint)chars,
                };
                var attributes = new Native.ObjectAttributes
                {
                    Length = (uint)sizeof(Native.ObjectAttributes),
                    RootDirectory = folder.DangerousGetHandle(),
                    ObjectName = (nint)(&text),
                    Attributes = 0x40, // OBJ_CASE_INSENSITIVE
                };
                Native.IoStatusBlock block;
                var status = Native.NtCreateFile(
                    out var handle, access, &attributes, &block, null, 0x80 /* normal */, share, disposition, options, null, 0);
                error = status < 0 ? Native.RtlNtStatusToDosError(status) : 0;
                return status < 0 ? null : new SafeFileHandle(handle, ownsHandle: true);
            }
        }
        finally
        {
            if (added)
                folder.DangerousRelease();
        }
    }

    /// <summary>FILE_RENAME_INFORMATION relative to the folder handle; the Win32 wrapper does not take one reliably.</summary>
    private static unsafe void Rename(SafeFileHandle file, SafeFileHandle folder, string name, bool replace, LocalPath target)
    {
        // Flags (4 bytes, padded to the pointer), RootDirectory, FileNameLength, FileName.
        var rootAt = IntPtr.Size;
        var lengthAt = rootAt + IntPtr.Size;
        var nameAt = lengthAt + sizeof(uint);
        var buffer = new byte[nameAt + (name.Length * 2) + IntPtr.Size];
        var added = false;
        try
        {
            folder.DangerousAddRef(ref added);
            fixed (byte* start = buffer)
            {
                start[0] = replace ? (byte)1 : (byte)0;
                *(nint*)(start + rootAt) = folder.DangerousGetHandle();
                *(uint*)(start + lengthAt) = (uint)(name.Length * 2);
                name.CopyTo(new Span<char>(start + nameAt, name.Length));

                Native.IoStatusBlock block;
                var status = Native.NtSetInformationFile(
                    file, &block, start, (uint)buffer.Length, 10 /* FileRenameInformation */);
                if (status < 0)
                    throw Native.Error(Native.RtlNtStatusToDosError(status), target);
            }
        }
        finally
        {
            if (added)
                folder.DangerousRelease();
        }
    }

    private static Native.FileInformation Information(SafeFileHandle handle, LocalPath path) =>
        Native.GetFileInformationByHandle(handle, out var information)
            ? information
            : throw Native.Error(Marshal.GetLastPInvokeError(), path);

    private static unsafe FsEntryType Type(SafeFileHandle handle, Native.FileInformation information, LocalPath path)
    {
        var tag = stackalloc uint[2]; // FILE_ATTRIBUTE_TAG_INFO
        tag[1] = 0;
        if ((information.Attributes & (uint)FileAttributes.ReparsePoint) != 0
            && !Native.GetFileInformationByHandleEx(handle, 9 /* FileAttributeTagInfo */, tag, 8))
        {
            throw Native.Error(Marshal.GetLastPInvokeError(), path);
        }

        return WindowsAttributes.Type(information.Attributes, tag[1]);
    }

    private static FileId Identity(Native.FileInformation information) =>
        new((((ulong)information.IndexHigh << 32) | information.IndexLow).ToString(CultureInfo.InvariantCulture));

    private static DateTimeOffset Time(long fileTime) => new(DateTime.FromFileTimeUtc(fileTime));

    private static unsafe VolumeInfo Volume(LocalPath path)
    {
        const int length = 1024;
        var mount = stackalloc char[length];
        if (!Native.GetVolumePathName(WindowsPaths.Extended(path.Value), mount, length))
            throw Native.Error(Marshal.GetLastPInvokeError(), path);

        // The volume functions do not all take the extended form of a drive root.
        var root = new string(mount);
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal) && root.Length > 5 && root[5] == ':')
            root = root[4..];
        var system = stackalloc char[64];
        if (!Native.GetVolumeInformation(root, null, 0, out var serial, out _, out _, system, 64))
            throw Native.Error(Marshal.GetLastPInvokeError(), path);

        // \\?\Volume{guid}\ ; drives without one (substituted, virtual) are told apart by the serial number alone.
        var guid = stackalloc char[64];
        var id = serial.ToString("X8", CultureInfo.InvariantCulture);
        if (Native.GetVolumeNameForVolumeMountPoint(root, guid, 64))
        {
            var name = new string(guid);
            var brace = name.IndexOf('{', StringComparison.Ordinal);
            if (brace >= 0)
                id = $"{name[brace..].TrimEnd('\\')}/{id}";
        }

        var type = new string(system);
        var stable = !type.StartsWith("FAT", StringComparison.OrdinalIgnoreCase)
            && !type.Equals("exFAT", StringComparison.OrdinalIgnoreCase);
        return new VolumeInfo(type, id, IsNetwork: false, stable);
    }

    private static unsafe List<FsEntry> List(LocalPath directory)
    {
        using var handle = TryOpen(directory, Native.ListDirectory | Native.ReadAttributes, Native.ShareAll, out var error)
            ?? throw (error is Native.FileNotFound
                ? new DirectoryNotFoundException($"No such folder: {directory}")
                : Native.Error(error, directory));

        switch (Type(handle, Information(handle, directory), directory))
        {
            case FsEntryType.Link:
                throw new UnsafePathException(directory, UnsafePathReason.Link);
            case not FsEntryType.Directory:
                throw new DirectoryNotFoundException($"Not a folder: {directory}");
        }

        var entries = new List<FsEntry>();
        var buffer = new byte[64 * 1024];
        var infoClass = 11; // FileIdBothDirectoryRestartInfo
        fixed (byte* start = buffer)
        {
            while (Native.GetFileInformationByHandleEx(handle, infoClass, start, buffer.Length))
            {
                infoClass = 10; // FileIdBothDirectoryInfo
                var at = 0;
                int next;
                do
                {
                    next = Add(entries, directory, buffer.AsSpan(at));
                    at += next;
                }
                while (next != 0);
            }
        }

        var last = Marshal.GetLastPInvokeError();
        return last is 18 /* ERROR_NO_MORE_FILES */ or Native.FileNotFound ? entries : throw Native.Error(last, directory);
    }

    /// <summary>Reads one FILE_ID_BOTH_DIR_INFO and returns the offset of the next one.</summary>
    private static int Add(List<FsEntry> entries, LocalPath directory, ReadOnlySpan<byte> record)
    {
        var next = BinaryPrimitives.ReadInt32LittleEndian(record);
        var nameLength = BinaryPrimitives.ReadInt32LittleEndian(record[60..]);

        // Char by char, so that unpaired surrogates survive and can be reported.
        var name = new string(MemoryMarshal.Cast<byte, char>(record.Slice(104, nameLength)));
        if (name is "." or "..")
            return next;

        var attributes = BinaryPrimitives.ReadUInt32LittleEndian(record[56..]);

        // For a reparse point the extended attribute size field holds the tag.
        var tag = (attributes & (uint)FileAttributes.ReparsePoint) != 0
            ? BinaryPrimitives.ReadUInt32LittleEndian(record[64..])
            : 0;
        var type = WindowsAttributes.Type(attributes, tag);
        entries.Add(new FsEntry(
            name,
            directory.Append(name),
            type,
            type == FsEntryType.File ? BinaryPrimitives.ReadInt64LittleEndian(record[40..]) : 0,
            Time(BinaryPrimitives.ReadInt64LittleEndian(record[24..])),
            WindowsAttributes.Flags(attributes, name),
            new FileId(BinaryPrimitives.ReadUInt64LittleEndian(record[96..]).ToString(CultureInfo.InvariantCulture))));
        return next;
    }

    /// <summary>A destination folder that any user can write to is refused (agente-pc.md 9, N9).</summary>
    private static WindowsDirectory Checked(SafeFileHandle handle, LocalPath path)
    {
        try
        {
            var type = Type(handle, Information(handle, path), path);
            if (type != FsEntryType.Directory)
            {
                throw new UnsafePathException(
                    path, type == FsEntryType.Link ? UnsafePathReason.Link : UnsafePathReason.NotADirectory);
            }

            if (WritableByAnyone(handle, path))
                throw new UnsafePathException(path, UnsafePathReason.WritableByOthers);

            return new WindowsDirectory(handle, path);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static bool WritableByAnyone(SafeFileHandle handle, LocalPath path)
    {
        // Add file, add folder, delete child, delete, change permissions or owner, and the generic forms of them.
        const int writes = 0x2 | 0x4 | 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x10000000 | 0x40000000;

        var error = Native.GetSecurityInfo(handle, 1 /* file */, 4 /* DACL */, 0, 0, 0, 0, out var pointer);
        if (error != 0)
            throw Native.Error((int)error, path);

        try
        {
            var bytes = new byte[Native.GetSecurityDescriptorLength(pointer)];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            var acl = new RawSecurityDescriptor(bytes, 0).DiscretionaryAcl;
            return acl is null || acl.OfType<CommonAce>().Any(ace =>
                ace.AceQualifier == AceQualifier.AccessAllowed
                && (ace.AceFlags & AceFlags.InheritOnly) == 0
                && ace.SecurityIdentifier.Value is "S-1-1-0" or "S-1-5-32-545" or "S-1-5-11"
                && (ace.AccessMask & writes) != 0);
        }
        finally
        {
            _ = Native.LocalFree(pointer);
        }
    }

    private void Validate(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!Rules.IsValidName(name))
            throw new ArgumentException($"Not a valid name: '{name}'.", nameof(name));
    }

    private static WindowsDirectory Own(DirectoryHandle handle) =>
        handle as WindowsDirectory ?? throw new ArgumentException("Not a folder of this file system.", nameof(handle));

    private sealed class WindowsDirectory(SafeFileHandle handle, LocalPath path) : DirectoryHandle
    {
        public SafeFileHandle Handle => handle;

        public override LocalPath Path => path;

        public override ValueTask DisposeAsync()
        {
            handle.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class WindowsTemp(SafeFileHandle file, string name) : WriteHandle
    {
        // The stream does not own the handle: the commit needs it even if the caller closed the stream.
        private readonly FileStream _content = new(new SafeFileHandle(file.DangerousGetHandle(), ownsHandle: false), FileAccess.Write);

        public SafeFileHandle File => file;

        public bool Committed { get; set; }

        public override string TempName => name;

        public override Stream Content => _content;

        public override async ValueTask DisposeAsync()
        {
            if (file.IsClosed)
                return;

            try
            {
                await _content.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                if (!Committed)
                    MarkForDeletion();
                file.Dispose();
            }
        }

        private unsafe void MarkForDeletion()
        {
            byte delete = 1;
            _ = Native.SetFileInformationByHandle(file, 4 /* FileDispositionInfo */, &delete, 1);
        }
    }
}
