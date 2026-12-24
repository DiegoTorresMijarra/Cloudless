using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Windows;

namespace DeviceCloud.Agent.Windows.Tests;

internal static class Machine
{
    public static IFileSystem Files() => new WindowsFileSystem();

    public static IProcessEnvironment Environment() => new WindowsProcessEnvironment();

    public static ITrashBin Trash() => new WindowsTrashBin();
}
