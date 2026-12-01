using ArchUnitNET.Loader;
using Xunit;
using Arch = ArchUnitNET.Domain.Architecture;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Issue 0040 (Q32): the out-of-band recovery of a superadmin is reachable only from the command line of the Host, never from an
/// inbound adapter of the API (REST, tus, MCP, planner).
/// </summary>
public class RecoveryRulesTests
{
    private const string RecoverAccess = "DeviceCloud.Identity.Application.Recovery.RecoverAccess";

    private static readonly string[] AllowedNamespaces =
    [
        "DeviceCloud.Identity.Application.Recovery", // the use case itself
        "DeviceCloud.Identity.Infrastructure", // its DI registration
        "DeviceCloud.Host.CommandLine", // identity recover
    ];

    private static readonly Lazy<Arch> Architecture = new(() =>
        new ArchLoader().LoadAssemblies(ArchitectureModel.AllExpectedAssemblies().Select(System.Reflection.Assembly.Load).ToArray()).Build());

    private static IEnumerable<string> TypesThatUseRecoverAccess() =>
        Architecture.Value.Types
            .Where(t => t.FullName != RecoverAccess && t.Dependencies.Any(d => d.Target.FullName == RecoverAccess))
            .Select(t => t.FullName);

    [Fact]
    public void Only_the_command_line_of_the_Host_uses_RecoverAccess()
    {
        var offenders = TypesThatUseRecoverAccess()
            .Where(t => !AllowedNamespaces.Any(n => t.StartsWith(n + ".", StringComparison.Ordinal)));

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_identity_recover_command_does_use_RecoverAccess() =>
        // Guards the rule above: it would pass for the wrong reason if the dependency were not detected at all.
        Assert.Contains(TypesThatUseRecoverAccess(), t => t.StartsWith("DeviceCloud.Host.CommandLine.", StringComparison.Ordinal));
}
