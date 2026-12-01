using System.Reflection;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0044 (ADR-0002, ADR-0006): EF Core and Npgsql appear only in Storage.Infrastructure; it knows no other module.</summary>
public class StoragePersistenceRulesTests
{
    private static readonly string[] PersistenceAssemblies = ["Microsoft.EntityFrameworkCore", "Npgsql"];

    private static string[] References(string assembly) =>
        Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!).ToArray();

    [Theory]
    [InlineData("DeviceCloud.Storage.Domain")]
    [InlineData("DeviceCloud.Storage.Application")]
    [InlineData("DeviceCloud.Storage.Contracts")]
    public void Only_Storage_Infrastructure_references_EF_Core_and_Npgsql(string assembly) =>
        Assert.DoesNotContain(References(assembly), n => PersistenceAssemblies.Any(p => n.StartsWith(p, StringComparison.Ordinal)));

    [Fact]
    public void Storage_Infrastructure_does_use_EF_Core() =>
        // Guards the rule above: if this stops being true the checks above would pass for the wrong reason.
        Assert.Contains(References("DeviceCloud.Storage.Infrastructure"), n => n == "Microsoft.EntityFrameworkCore");

    [Fact]
    public void Storage_Infrastructure_references_only_its_own_module_and_no_other_module_internals()
    {
        var modules = References("DeviceCloud.Storage.Infrastructure").Where(n => n.StartsWith("DeviceCloud.", StringComparison.Ordinal)).ToArray();

        Assert.All(modules, n => Assert.True(
            n is "DeviceCloud.Storage.Domain" or "DeviceCloud.Storage.Application" || n.EndsWith(".Contracts", StringComparison.Ordinal),
            $"Storage.Infrastructure references {n}, which is neither its own module nor a Contracts assembly."));
    }
}
