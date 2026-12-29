using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issues 0269 and 0270 (ADR-0002, approvals.md): isolation of the Approvals module.</summary>
public class ApprovalsRulesTests
{
    private static readonly string[] Frameworks = ["Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore"];

    private static string[] References(string assembly) =>
        Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!).ToArray();

    [Theory]
    [InlineData("DeviceCloud.Approvals.Domain")]
    [InlineData("DeviceCloud.Approvals.Application")]
    [InlineData("DeviceCloud.Approvals.Contracts")]
    public void Approvals_Domain_Application_and_Contracts_reference_no_EF_Core_Npgsql_or_ASP_NET_Core(string assembly) =>
        Assert.DoesNotContain(References(assembly), n => Frameworks.Any(p => n.StartsWith(p, StringComparison.Ordinal)));

    [Fact]
    public void Approvals_Domain_references_no_other_project()
    {
        var csproj = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "DeviceCloud.Approvals.Domain.csproj", SearchOption.AllDirectories).Single();
        Assert.Empty(XDocument.Load(csproj).Descendants("ProjectReference"));
    }
}
