using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0108 (ADR-0011): the shared wire contracts depend on no server project, so the agents can use them alone.</summary>
public class SharedContractsRulesTests
{
    [Fact]
    public void Shared_Contracts_assembly_references_no_DeviceCloud_assembly()
    {
        var references = Assembly.Load("DeviceCloud.Contracts").GetReferencedAssemblies().Select(a => a.Name!).ToArray();
        Assert.DoesNotContain(references, n => n.StartsWith("DeviceCloud.", StringComparison.Ordinal));
        Assert.DoesNotContain(references, n => n.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) || n.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
    }

    [Fact]
    public void Shared_Contracts_project_file_references_no_project()
    {
        var csproj = Path.Combine(RepoPaths.Root, "src", "Shared", "DeviceCloud.Contracts", "DeviceCloud.Contracts.csproj");
        Assert.Empty(XDocument.Load(csproj).Descendants("ProjectReference"));
    }

    [Fact]
    public void Backup_V1_DTOs_live_in_the_versioned_namespace()
    {
        var types = Assembly.Load("DeviceCloud.Contracts").GetTypes().Where(t => t.IsPublic && t.Namespace?.StartsWith("DeviceCloud.Contracts.Backup", StringComparison.Ordinal) == true);
        Assert.All(types, t => Assert.Equal("DeviceCloud.Contracts.Backup.V1", t.Namespace));
        Assert.Contains(types, t => t.Name == "ProtocolInfo");
    }
}
