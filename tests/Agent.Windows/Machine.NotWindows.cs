using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Windows.Tests;

// Never reached: every test is skipped outside Windows.
internal static class Machine
{
    public static IFileSystem Files() => throw new PlatformNotSupportedException();

    public static IProcessEnvironment Environment() => throw new PlatformNotSupportedException();

    public static ITrashBin Trash() => throw new PlatformNotSupportedException();
}
