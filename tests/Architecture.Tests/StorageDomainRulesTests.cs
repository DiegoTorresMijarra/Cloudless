using System.Reflection;
using System.Xml.Linq;
using ArchUnitNET.Loader;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using Arch = ArchUnitNET.Domain.Architecture;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0041 (ADR-0002): the Storage domain is plain C#, with no EF Core, ASP.NET Core or other framework.</summary>
public class StorageDomainRulesTests
{
    private const string Domain = "DeviceCloud.Storage.Domain";

    private static readonly Lazy<Arch> Architecture = new(() =>
        new ArchLoader().LoadAssemblies(Assembly.Load(Domain)).Build());

    [Fact]
    public void Storage_Domain_has_types_and_uses_no_EF_Core_or_ASP_NET_Core_type()
    {
        // Guards the rule: with an empty domain it would pass for the wrong reason.
        Assert.Contains(Architecture.Value.Types, t => t.FullName == "DeviceCloud.Storage.Domain.Node");

        var rule = Types().That().ResideInNamespaceMatching(@"^DeviceCloud\.Storage\.Domain(\.|$)")
            .Should().NotDependOnAnyTypesThat()
            .ResideInNamespaceMatching(@"^(Microsoft\.EntityFrameworkCore|Microsoft\.AspNetCore|Npgsql)(\.|$)");

        var failures = rule.Evaluate(Architecture.Value).Where(r => !r.Passed).Select(r => r.Description).ToArray();
        Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Storage_Domain_references_no_assembly_of_those_frameworks()
    {
        Assert.DoesNotContain(Assembly.Load(Domain).GetReferencedAssemblies(),
            a => a.Name!.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
              || a.Name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
              || a.Name.StartsWith("Npgsql", StringComparison.Ordinal));
    }

    [Fact]
    public void Storage_Domain_project_has_no_project_or_package_references()
    {
        var csproj = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), Domain + ".csproj", SearchOption.AllDirectories).Single();
        var doc = XDocument.Load(csproj);

        Assert.Empty(doc.Descendants("ProjectReference"));
        Assert.Empty(doc.Descendants("PackageReference"));
    }
}
