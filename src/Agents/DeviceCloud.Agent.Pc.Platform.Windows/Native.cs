using System.ComponentModel;
using System.Runtime.InteropServices;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

internal static partial class Native
{
    public const uint ListDirectory = 0x1;
    public const uint AddFile = 0x2;
    public const uint AddSubdirectory = 0x4;
    public const uint Traverse = 0x20;
    public const uint ReadAttributes = 0x80;
    public const uint Delete = 0x10000;
    public const uint ReadControl = 0x20000;
    public const uint Synchronize = 0x100000;
    public const uint GenericWrite = 0x40000000;
    public const uint GenericRead = 0x80000000;

    public const uint ShareRead = 0x1;
    public const uint ShareAll = 0x7;

    public const uint OpenExisting = 3;
    public const uint BackupSemantics = 0x02000000;
    public const uint OpenReparsePoint = 0x00200000;
    public const uint SequentialScan = 0x08000000;

    // NtCreateFile dispositions and options.
    public const uint FileCreate = 2;
    public const uint FileOpen = 1;
    public const uint FileOpenIf = 3;
    public const uint DirectoryFile = 0x1;
    public const uint SynchronousIoNonAlert = 0x20;
    public const uint NonDirectoryFile = 0x40;

    public const int FileNotFound = 2;
    public const int PathNotFound = 3;
    public const int AccessDenied = 5;
    public const int NotReady = 21;
    public const int SharingViolation = 32;
    public const int LockViolation = 33;
    public const int BadNetPath = 53;
    public const int BadNetName = 67;
    public const int InvalidName = 123;
    public const int Directory = 267;
    public const int NoMediaInDrive = 1112;

    public const uint DriveNoRootDir = 1;
    public const uint DriveRemote = 4;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, void* buffer, int size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, void* buffer, int size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetFileTime(SafeFileHandle handle, nint creation, nint lastAccess, in long lastWrite);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FlushFileBuffers(SafeFileHandle handle);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetDriveType(string root);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool GetVolumePathName(string name, char* volumePath, int length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, char* volumeName, int length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool GetVolumeInformation(
        string root, char* volumeName, int volumeNameLength, out uint serial, out uint componentLength, out uint flags,
        char* fileSystemName, int fileSystemNameLength);

    [LibraryImport("ntdll.dll")]
    public static unsafe partial int NtCreateFile(
        out nint handle, uint access, ObjectAttributes* attributes, IoStatusBlock* status, long* allocationSize,
        uint fileAttributes, uint share, uint disposition, uint options, void* extendedAttributes, uint extendedLength);

    [LibraryImport("ntdll.dll")]
    public static unsafe partial int NtSetInformationFile(
        SafeFileHandle handle, IoStatusBlock* status, void* information, uint length, int informationClass);

    [LibraryImport("ntdll.dll")]
    public static partial int RtlNtStatusToDosError(int status);

    [LibraryImport("advapi32.dll")]
    public static partial uint GetSecurityInfo(
        SafeFileHandle handle, int objectType, uint information, nint owner, nint group, nint dacl, nint sacl, out nint descriptor);

    [LibraryImport("advapi32.dll")]
    public static partial uint GetSecurityDescriptorLength(nint descriptor);

    [LibraryImport("kernel32.dll")]
    public static partial nint LocalFree(nint memory);

    public const uint ProcessModeBackgroundBegin = 0x00100000;

    // SHFileOperationW
    public const uint OperationDelete = 0x3;
    public const ushort Silent = 0x4;
    public const ushort NoConfirmation = 0x10;
    public const ushort AllowUndo = 0x40;
    public const ushort NoErrorUi = 0x400;

    [StructLayout(LayoutKind.Sequential)]
    public struct PowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    /// <summary><c>SHFILEOPSTRUCTW</c> with the alignment of x64 and Arm64.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FileOperation
    {
        public nint Window;
        public uint Function;
        public nint From;
        public nint To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public nint NameMappings;
        public nint ProgressTitle;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetSystemPowerStatus(out PowerStatus status);

    [LibraryImport("kernel32.dll")]
    public static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetPriorityClass(nint process, uint priorityClass);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateHardLinkW(string name, string existing, nint security);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint size);

    [LibraryImport("shell32.dll")]
    public static partial int SHFileOperationW(ref FileOperation operation);

    /// <summary>The exception the rest of the agent expects for a Win32 error.</summary>
    public static Exception Error(int code, LocalPath path)
    {
        var message = $"{new Win32Exception(code).Message} ({code}): {path}";
        return code switch
        {
            FileNotFound => new FileNotFoundException(message),
            PathNotFound => new DirectoryNotFoundException(message),
            AccessDenied => new UnauthorizedAccessException(message),
            SharingViolation or LockViolation => new FileLockedException(path),
            // The Win32 code travels in the HResult, which is how a full disk is told apart.
            _ => new IOException(message, unchecked((int)0x80070000) | code),
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileInformation
    {
        public uint Attributes;
        public uint CreationLow, CreationHigh;
        public uint AccessLow, AccessHigh;
        public uint WriteLow, WriteHigh;
        public uint VolumeSerial;
        public uint SizeHigh, SizeLow;
        public uint Links;
        public uint IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ObjectAttributes
    {
        public uint Length;
        public nint RootDirectory;
        public nint ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IoStatusBlock
    {
        public nint Status;
        public nint Information;
    }
}
