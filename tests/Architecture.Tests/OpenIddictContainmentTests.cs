using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0022 (ADR-0008): OpenIddict, and the EF Core ring of Data Protection, live only in the adapter.</summary>
public class OpenIddictContainmentTests
{
    private const string Adapter = "DeviceCloud.Adapters.Identity.OpenIddict";

    public static IEnumerable<object[]> OtherAssemblies() =>
        ArchitectureModel.AllExpectedAssemblies().Where(a => a != Adapter).Select(a => new object[] { a });

    [Theory]
    [MemberData(nameof(OtherAssemblies))]
    public void No_other_assembly_references_OpenIddict(string assembly) =>
        Assert.DoesNotContain(Assembly.Load(assembly).GetReferencedAssemblies(),
            a => a.Name!.StartsWith("OpenIddict", StringComparison.Ordinal));

    [Fact]
    public void The_adapter_does_use_OpenIddict() =>
        // Guards the rule above: if this stops being true the checks would pass for the wrong reason.
        Assert.Contains(Assembly.Load(Adapter).GetReferencedAssemblies(), a => a.Name == "OpenIddict.Server");

    [Fact]
    public void The_adapter_references_only_Identity_Application_and_Identity_Contracts()
    {
        var references = ProjectReferences(Adapter);

        Assert.Equal(["DeviceCloud.Identity.Application", "DeviceCloud.Identity.Contracts"], references.Order().ToArray());
    }

    [Fact]
    public void Only_the_adapter_declares_OpenIddict_and_the_Data_Protection_EF_Core_packages()
    {
        var offenders = new List<string>();
        foreach (var project in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(project);
            if (name == Adapter) continue;
            offenders.AddRange(XDocument.Load(project).Descendants("PackageReference")
                .Select(p => p.Attribute("Include")?.Value ?? "")
                .Where(p => p.StartsWith("OpenIddict", StringComparison.Ordinal) || p.StartsWith("Microsoft.AspNetCore.DataProtection", StringComparison.Ordinal))
                .Select(p => $"{name} -> {p}"));
        }

        Assert.Empty(offenders);
    }

    private static IEnumerable<string> ProjectReferences(string project)
    {
        var file = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), project + ".csproj", SearchOption.AllDirectories).Single();
        return XDocument.Load(file).Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value));
    }
}
