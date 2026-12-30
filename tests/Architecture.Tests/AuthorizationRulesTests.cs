using System.Reflection;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Issue 0049 (ADR-0002, authorization.md 3.4): the provisional policy of E2 reads only <c>Storage.Contracts</c>, <c>Identity.Contracts</c> and
/// <c>Audit.Contracts</c>; Storage knows Authorization only through <c>Authorization.Contracts</c>. That breaks the cycle Storage -> Authorization -> Storage.
/// </summary>
public class AuthorizationRulesTests
{
    private static string[] ModuleReferences(string assembly) =>
        Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("DeviceCloud.", StringComparison.Ordinal)).ToArray();

    [Theory]
    [InlineData("DeviceCloud.Authorization.Application")]
    [InlineData("DeviceCloud.Authorization.Infrastructure")]
    public void Authorization_reads_other_modules_only_through_their_Contracts(string assembly)
    {
        var allowed = new[]
        {
            "DeviceCloud.Authorization.Domain", "DeviceCloud.Authorization.Application", "DeviceCloud.Authorization.Contracts",
            "DeviceCloud.Storage.Contracts", "DeviceCloud.Identity.Contracts", "DeviceCloud.Audit.Contracts",
            "DeviceCloud.Approvals.Contracts", // The approvable operations of approvals.md §3.2 (issue 0287) implement its port.
        };

        Assert.All(ModuleReferences(assembly), n => Assert.True(allowed.Contains(n), $"{assembly} references {n}, which is not allowed."));
    }

    [Fact]
    public void The_provisional_policy_does_use_Storage_and_Identity_Contracts()
    {
        // Guards the rule above: if the policy stopped using them the check would pass for the wrong reason.
        var references = ModuleReferences("DeviceCloud.Authorization.Application");

        Assert.Contains("DeviceCloud.Storage.Contracts", references);
        Assert.Contains("DeviceCloud.Identity.Contracts", references);
    }

    [Theory]
    [InlineData("DeviceCloud.Storage.Domain")]
    [InlineData("DeviceCloud.Storage.Application")]
    [InlineData("DeviceCloud.Storage.Infrastructure")]
    [InlineData("DeviceCloud.Storage.Contracts")]
    public void Storage_knows_Authorization_only_through_its_Contracts(string assembly) =>
        Assert.All(ModuleReferences(assembly).Where(n => n.StartsWith("DeviceCloud.Authorization.", StringComparison.Ordinal)),
            n => Assert.Equal("DeviceCloud.Authorization.Contracts", n));

    [Fact]
    public void Authorization_Domain_references_no_other_DeviceCloud_assembly() =>
        Assert.Empty(ModuleReferences("DeviceCloud.Authorization.Domain"));

    [Fact]
    public void Authorization_Contracts_references_no_internals_and_no_frameworks()
    {
        var references = Assembly.Load("DeviceCloud.Authorization.Contracts").GetReferencedAssemblies().Select(a => a.Name!).ToArray();

        Assert.All(references.Where(n => n.StartsWith("DeviceCloud.", StringComparison.Ordinal)), n => Assert.Equal("DeviceCloud.Identity.Contracts", n));
        Assert.DoesNotContain(references, n => n.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) || n.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("DeviceCloud.Authorization.Domain")]
    [InlineData("DeviceCloud.Authorization.Application")]
    public void Authorization_Domain_and_Application_know_neither_EF_Core_nor_ASP_NET_Core(string assembly) =>
        Assert.DoesNotContain(Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!),
            n => n.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) || n.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) || n.StartsWith("Npgsql", StringComparison.Ordinal));
}
