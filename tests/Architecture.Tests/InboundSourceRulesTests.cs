using System.Text.RegularExpressions;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Final review of E1 (0016): constants such as the error codes are inlined by the compiler, so a use of a Domain constant leaves
/// no type reference in the IL and the type rules cannot see it. This rule reads the source of the inbound adapters instead: no
/// <c>using</c> of, and no qualified name inside, the Domain or Infrastructure of any module. The csproj references are covered
/// by <see cref="ProjectDependencyRules"/>.
/// </summary>
public class InboundSourceRulesTests
{
    private static readonly string[] InboundProjects = ["DeviceCloud.Api", "DeviceCloud.Upload", "DeviceCloud.Mcp", "DeviceCloud.Jobs"];

    private static readonly Regex Forbidden = new(
        $@"\bDeviceCloud\.({string.Join("|", ArchitectureModel.Modules)})\.(Domain|Infrastructure)\b", RegexOptions.Compiled);

    public static IEnumerable<string> SourceFiles(string root)
    {
        var inbound = Path.Combine(root, "src", "Server", "Inbound");
        foreach (var project in InboundProjects)
        {
            var dir = Path.Combine(inbound, project);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(dir, file).Replace('\\', '/');
                if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal)) continue;
                yield return file;
            }
        }
    }

    public static IEnumerable<string> Violations(string file, string source) =>
        source.Split('\n')
            .Select((line, i) => (line, i))
            .Where(l => !l.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Forbidden.IsMatch(l.line))
            .Select(l => $"{file}:{l.i + 1}: {l.line.Trim()}");

    [Fact]
    public void Inbound_adapters_do_not_name_the_Domain_or_Infrastructure_of_a_module_in_their_source()
    {
        var files = SourceFiles(RepoPaths.Root).ToList();
        Assert.NotEmpty(files);

        var violations = files.SelectMany(f => Violations(Path.GetRelativePath(RepoPaths.Root, f), File.ReadAllText(f))).ToList();

        Assert.True(violations.Count == 0, "Inbound adapters only use Application and Contracts:\n" + string.Join("\n", violations));
    }

    [Theory]
    [InlineData("using DeviceCloud.Identity.Domain.Errors;")]
    [InlineData("var code = DeviceCloud.Identity.Domain.Errors.IdentityErrorCodes.UserNotFound;")]
    [InlineData("using DeviceCloud.Storage.Infrastructure;")]
    public void The_rule_catches_a_using_or_a_qualified_name(string line) =>
        // Guards the rule above: it would pass for the wrong reason if the pattern did not match.
        Assert.Single(Violations("canary.cs", line));

    [Theory]
    [InlineData("using DeviceCloud.Identity.Contracts;")]
    [InlineData("using DeviceCloud.Identity.Application.Login;")]
    [InlineData("// DeviceCloud.Identity.Domain is not referenced here")]
    public void The_rule_lets_Application_Contracts_and_comments_through(string line) =>
        Assert.Empty(Violations("canary.cs", line));
}
