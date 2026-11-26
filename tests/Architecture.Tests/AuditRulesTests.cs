using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0020: how Identity reaches Audit, and where persistence lives in the Audit module.</summary>
public class AuditRulesTests
{
    private static readonly string[] PersistenceAssemblies = ["Microsoft.EntityFrameworkCore", "Npgsql"];

    private static IEnumerable<string> ProjectReferences(string csprojPath) =>
        XDocument.Load(csprojPath).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(((string)e.Attribute("Include")!).Replace('\\', '/')));

    [Fact]
    public void Identity_projects_reference_only_Audit_Contracts_of_the_Audit_module()
    {
        var identityProjects = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "DeviceCloud.Identity.*.csproj", SearchOption.AllDirectories);

        var auditRefs = identityProjects.SelectMany(ProjectReferences)
            .Where(r => r.StartsWith("DeviceCloud.Audit.", StringComparison.Ordinal)).Distinct().ToArray();

        Assert.All(auditRefs, r => Assert.Equal("DeviceCloud.Audit.Contracts", r));
    }

    [Fact]
    public void Identity_Application_references_Audit_Contracts_to_use_IAuditLog()
    {
        // Guards the rule above: it would pass for the wrong reason if Identity never referenced Audit at all.
        var csproj = Path.Combine(RepoPaths.Root, "src/Server/Modules/Identity/DeviceCloud.Identity.Application/DeviceCloud.Identity.Application.csproj");

        Assert.Contains("DeviceCloud.Audit.Contracts", ProjectReferences(csproj));
    }

    [Theory]
    [InlineData("DeviceCloud.Audit.Domain")]
    [InlineData("DeviceCloud.Audit.Application")]
    [InlineData("DeviceCloud.Audit.Contracts")]
    public void Only_Audit_Infrastructure_references_EF_Core_and_Npgsql(string assembly)
    {
        var referenced = Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!)
            .Where(n => PersistenceAssemblies.Any(p => n.StartsWith(p, StringComparison.Ordinal)));

        Assert.Empty(referenced);
    }

    [Fact]
    public void Audit_Infrastructure_does_use_EF_Core()
    {
        var referenced = Assembly.Load("DeviceCloud.Audit.Infrastructure").GetReferencedAssemblies().Select(a => a.Name);

        Assert.Contains("Microsoft.EntityFrameworkCore", referenced);
    }
}
