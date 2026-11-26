using System.Reflection;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0017: EF Core and Npgsql appear only in Identity.Infrastructure (checked on the compiled assemblies).</summary>
public class IdentityPersistenceRulesTests
{
    private static readonly string[] PersistenceAssemblies = ["Microsoft.EntityFrameworkCore", "Npgsql"];

    private static string[] ReferencedPersistence(string assembly) =>
        Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!)
            .Where(n => PersistenceAssemblies.Any(p => n.StartsWith(p, StringComparison.Ordinal))).ToArray();

    [Theory]
    [InlineData("DeviceCloud.Identity.Domain")]
    [InlineData("DeviceCloud.Identity.Application")]
    [InlineData("DeviceCloud.Identity.Contracts")]
    public void Only_Identity_Infrastructure_references_EF_Core_and_Npgsql(string assembly) =>
        Assert.Empty(ReferencedPersistence(assembly));

    [Fact]
    public void Identity_Infrastructure_does_use_EF_Core() =>
        // Guards the rule above: if this stops being true the checks above would pass for the wrong reason.
        Assert.Contains("Microsoft.EntityFrameworkCore", ReferencedPersistence("DeviceCloud.Identity.Infrastructure"));

    [Fact]
    public void Identity_Application_does_not_reference_Identity_Infrastructure() =>
        Assert.DoesNotContain(Assembly.Load("DeviceCloud.Identity.Application").GetReferencedAssemblies(),
            a => a.Name == "DeviceCloud.Identity.Infrastructure");
}
