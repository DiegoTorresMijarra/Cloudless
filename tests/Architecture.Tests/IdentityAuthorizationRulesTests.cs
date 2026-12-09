using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0080: Identity asks the «assigned» condition of Authorization and reaches it only through <c>Authorization.Contracts</c>.</summary>
public class IdentityAuthorizationRulesTests
{
    private static IEnumerable<string> ProjectReferences(string csprojPath) =>
        XDocument.Load(csprojPath).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(((string)e.Attribute("Include")!).Replace('\\', '/')));

    [Fact]
    public void Identity_projects_reference_only_Authorization_Contracts_of_the_Authorization_module()
    {
        var identityProjects = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "DeviceCloud.Identity.*.csproj", SearchOption.AllDirectories);

        var refs = identityProjects.SelectMany(ProjectReferences)
            .Where(r => r.StartsWith("DeviceCloud.Authorization.", StringComparison.Ordinal)).Distinct().ToArray();

        Assert.All(refs, r => Assert.Equal("DeviceCloud.Authorization.Contracts", r));
    }

    [Fact]
    public void Identity_Application_references_Authorization_Contracts_to_use_IAdministrationScope()
    {
        // Guards the rule above: it would pass for the wrong reason if Identity never referenced Authorization at all.
        var csproj = Path.Combine(RepoPaths.Root, "src/Server/Modules/Identity/DeviceCloud.Identity.Application/DeviceCloud.Identity.Application.csproj");

        Assert.Contains("DeviceCloud.Authorization.Contracts", ProjectReferences(csproj));
    }
}
