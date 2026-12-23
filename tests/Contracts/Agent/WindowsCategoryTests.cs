namespace DeviceCloud.Contract.Tests.Agent;

/// <summary>Canary of the category: it must show as skipped on Linux and pass on Windows.</summary>
public class WindowsCategoryTests
{
    [WindowsFact]
    public void Windows_tests_only_run_on_Windows() => Assert.True(OperatingSystem.IsWindows());
}
