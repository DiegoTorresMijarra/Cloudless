using System.Reflection;
using System.Xml.Linq;
using ArchUnitNET.Loader;
using Xunit;
using Arch = ArchUnitNET.Domain.Architecture;

namespace DeviceCloud.Architecture.Tests;

public static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DeviceCloud.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("DeviceCloud.slnx not found above " + AppContext.BaseDirectory);
    }
}

public class RealSolutionArchitectureTests
{
    private static readonly Lazy<Arch> Architecture = new(() =>
    {
        var assemblies = ArchitectureModel.AllExpectedAssemblies().Select(System.Reflection.Assembly.Load).ToArray();
        return new ArchLoader().LoadAssemblies(assemblies).Build();
    });

    public static IEnumerable<object[]> ExpectedAssemblies() =>
        ArchitectureModel.AllExpectedAssemblies().Select(a => new object[] { a });

    public static IEnumerable<object[]> TypeRules() =>
        TypeDependencyRules.Build(@"DeviceCloud\.").Select(r => new object[] { r.Name });

    [Theory]
    [MemberData(nameof(ExpectedAssemblies))]
    public void Expected_assembly_exists_and_is_loadable(string name)
    {
        var assembly = System.Reflection.Assembly.Load(name);
        Assert.Equal(name, assembly.GetName().Name);
        Assert.Contains(Architecture.Value.Assemblies, a => a.Name == name);
    }

    [Fact]
    public void No_production_project_is_missing_from_the_expected_list()
    {
        var onDisk = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension).Order().ToArray();
        Assert.Equal(ArchitectureModel.AllExpectedAssemblies().Order().ToArray(), onDisk);
    }

    [Theory]
    [MemberData(nameof(TypeRules))]
    public void Type_rule_holds(string ruleName)
    {
        var rule = TypeDependencyRules.Build(@"DeviceCloud\.").Single(r => r.Name == ruleName).Rule;
        var failures = rule.Evaluate(Architecture.Value).Where(r => !r.Passed).Select(r => r.Description).ToArray();
        Assert.True(failures.Length == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Project_references_respect_the_dependency_rules()
    {
        var violations = ProjectDependencyRules.Violations(ReadProjectReferences()).ToArray();
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Every_project_is_classified()
    {
        foreach (var name in ArchitectureModel.AllExpectedAssemblies())
            Assert.NotEqual(ComponentKind.Unknown, Component.Parse(name).Kind);
    }

    private static IEnumerable<(string From, string To)> ReadProjectReferences()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var from = Path.GetFileNameWithoutExtension(file);
            foreach (var reference in XDocument.Load(file).Descendants("ProjectReference"))
                yield return (from, Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value));
        }
    }
}
