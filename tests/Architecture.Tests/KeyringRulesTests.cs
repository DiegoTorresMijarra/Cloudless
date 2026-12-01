using ArchUnitNET.Loader;
using Xunit;
using Arch = ArchUnitNET.Domain.Architecture;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Issue 0448 (ADR-0046): the installation certificate of the Data Protection ring is created only by the command line of the
/// Host (<c>keyring create-certificate</c>) and loaded only by the OpenIddict adapter. No inbound adapter of the API (REST, tus,
/// MCP, planner) creates, loads or rotates it.
/// </summary>
public class KeyringRulesTests
{
    private const string Factory = "DeviceCloud.Adapters.Identity.OpenIddict.Certificates.DataProtectionCertificateFactory";
    private const string Loader = "DeviceCloud.Adapters.Identity.OpenIddict.Certificates.DataProtectionCertificateLoader";
    private const string DataProtectionBuilderExtensions = "Microsoft.AspNetCore.DataProtection.DataProtectionBuilderExtensions";
    private const string X509CertificateLoader = "System.Security.Cryptography.X509Certificates.X509CertificateLoader";
    private const string Adapter ="DeviceCloud.Adapters.Identity.OpenIddict";
    private const string CommandLine = "DeviceCloud.Host.CommandLine";

    private static readonly Lazy<Arch> Architecture = new(() =>
        new ArchLoader().LoadAssemblies(ArchitectureModel.AllExpectedAssemblies().Select(System.Reflection.Assembly.Load).ToArray()).Build());

    private static IEnumerable<string> TypesThatUse(string target) =>
        Architecture.Value.Types
            .Where(t => t.FullName != target && t.Dependencies.Any(d => d.Target.FullName == target))
            .Select(t => t.FullName);

    private static bool In(string type, string ns) => type.StartsWith(ns + ".", StringComparison.Ordinal);

    [Fact]
    public void Only_the_command_line_of_the_Host_and_the_adapter_create_the_certificate() =>
        Assert.DoesNotContain(TypesThatUse(Factory), t => !In(t, CommandLine) && !In(t, Adapter));

    [Fact]
    public void Only_the_adapter_loads_the_certificate() =>
        Assert.DoesNotContain(TypesThatUse(Loader), t => !In(t, Adapter));

    [Fact]
    public void Only_the_adapter_configures_the_encryption_of_the_ring() =>
        Assert.DoesNotContain(TypesThatUse(DataProtectionBuilderExtensions), t => !In(t, Adapter));

    [Fact]
    public void Only_the_adapter_and_the_command_line_of_the_Host_load_certificates() =>
        Assert.DoesNotContain(TypesThatUse(X509CertificateLoader), t => !In(t, Adapter) && !In(t, CommandLine));

    [Fact]
    public void The_adapter_does_load_certificates() =>
        Assert.Contains(TypesThatUse(X509CertificateLoader), t => In(t, Adapter));

    [Fact]
    public void The_keyring_create_certificate_command_does_use_the_factory() =>
        // Guards the rules above: they would pass for the wrong reason if the dependencies were not detected at all.
        Assert.Contains(TypesThatUse(Factory), t => In(t, CommandLine));

    [Fact]
    public void The_adapter_does_configure_the_encryption_of_the_ring() =>
        Assert.Contains(TypesThatUse(DataProtectionBuilderExtensions), t => In(t, Adapter));
}
