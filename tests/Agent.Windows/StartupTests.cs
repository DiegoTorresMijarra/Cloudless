using System.Security.Principal;
using DeviceCloud.Contract.Tests.Agent;

namespace DeviceCloud.Agent.Windows.Tests;

/// <summary>Issue 0213: the published agent, started from the elevated console of the runner.</summary>
[Trait("Category", WindowsCategory.Name)]
public sealed class StartupTests
{
    [WindowsFact]
    public void The_background_agent_refuses_to_start_elevated_without_allow_privileged()
    {
        var agent = Environment.GetEnvironmentVariable("DC_AGENT_EXE");
        Assert.True(File.Exists(agent), $"DC_AGENT_EXE must point to the published devicecloud-agent.exe; it is '{agent}'.");
#pragma warning disable CA1416 // WindowsFact: only runs on Windows.
        using var identity = WindowsIdentity.GetCurrent();
        Assert.True(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator), "This test needs an elevated console.");
#pragma warning restore CA1416

        var (exit, output) = Sandbox.Run(agent!, "run", "--background");

        Assert.True(exit == 1 && output.Contains("--allow-privileged", StringComparison.Ordinal), $"exit {exit}, output:\n{output}");
    }
}
