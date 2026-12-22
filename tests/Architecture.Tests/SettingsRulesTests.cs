using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0136: what the Settings module may use and who may use its contracts.</summary>
public class SettingsRulesTests
{
    private static readonly string[] Frameworks = ["Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore"];

    private static IEnumerable<string> ProjectReferences(string csprojPath) =>
        XDocument.Load(csprojPath).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(((string)e.Attribute("Include")!).Replace('\\', '/')));

    [Theory]
    [InlineData("DeviceCloud.Settings.Domain")]
    [InlineData("DeviceCloud.Settings.Application")]
    [InlineData("DeviceCloud.Settings.Contracts")]
    public void Settings_core_does_not_reference_EF_Core_Npgsql_or_ASP_NET_Core(string assembly)
    {
        var referenced = Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!)
            .Where(n => Frameworks.Any(f => n.StartsWith(f, StringComparison.Ordinal)));

        Assert.Empty(referenced);
    }

    [Fact]
    public void Settings_Application_references_only_Identity_and_Audit_Contracts_of_other_modules()
    {
        var csproj = Path.Combine(RepoPaths.Root, "src/Server/Modules/Settings/DeviceCloud.Settings.Application/DeviceCloud.Settings.Application.csproj");

        var foreign = ProjectReferences(csproj).Where(r => !r.StartsWith("DeviceCloud.Settings.", StringComparison.Ordinal)).Order();

        Assert.Equal(["DeviceCloud.Audit.Contracts", "DeviceCloud.Identity.Contracts"], foreign);
    }

    [Theory]
    [InlineData("DeviceCloud.Backup.Domain")]
    [InlineData("DeviceCloud.Backup.Application")]
    [InlineData("DeviceCloud.Ingest.Domain")]
    [InlineData("DeviceCloud.Audit.Application")]
    public void A_Domain_or_Application_of_another_module_cannot_reference_Settings_Contracts(string from)
    {
        var reason = ProjectDependencyRules.Check(Component.Parse(from), Component.Parse("DeviceCloud.Settings.Contracts"));

        Assert.Contains("Settings rule", reason ?? "(allowed)");
    }

    [Theory]
    [InlineData("DeviceCloud.Backup.Infrastructure")]
    [InlineData("DeviceCloud.Settings.Application")]
    [InlineData("DeviceCloud.Api")]
    [InlineData("DeviceCloud.Host")]
    public void Infrastructure_adapters_and_Settings_itself_can(string from) =>
        Assert.Null(ProjectDependencyRules.Check(Component.Parse(from), Component.Parse("DeviceCloud.Settings.Contracts")));
}
