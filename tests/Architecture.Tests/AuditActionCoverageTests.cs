using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Issue 0177: the catalog of audit actions is the code (every <c>*AuditActions</c> class of a <c>Contracts</c> assembly). An action that no Unit or
/// Integration test names, or a settings action the document of the module does not list, fails. <see cref="StorageAuditCoverageTests"/> and
/// <see cref="AuthorizationAuditCoverageTests"/> add the checks of their own modules (use case and document).
/// </summary>
public sealed class AuditActionCoverageTests
{
    private static readonly string[] Modules = ["Audit", "Authorization", "Backup", "Identity", "Ingest", "Settings", "Storage"];

    /// <summary>Declared for a later phase (identity.md §15.4, E8): no code emits them yet.</summary>
    private static readonly string[] NotEmittedYet = ["OAuthClientRegistered", "OAuthClientUpdated", "OAuthClientDisabled"];

    private static IReadOnlyList<(string Class, string Name, string Value)> Catalog() =>
        Modules.SelectMany(m => Assembly.Load($"DeviceCloud.{m}.Contracts").GetExportedTypes())
            .Where(t => t.Name.EndsWith("AuditActions", StringComparison.Ordinal))
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (t.Name, f.Name, (string)f.GetRawConstantValue()!)))
            .ToList();

    private static IReadOnlyList<string> Unreferenced(IEnumerable<(string Class, string Name, string Value)> catalog, IReadOnlyList<string> texts) =>
        catalog.Where(a => !texts.Any(t => Regex.IsMatch(t, $@"\b{a.Class}\s*\.\s*{a.Name}\b") || t.Contains($"\"{a.Value}\"", StringComparison.Ordinal)))
            .Select(a => a.Value).Order().ToList();

    private static IEnumerable<string> Sources(string directory) =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, directory), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [Fact]
    public void The_check_flags_an_action_that_no_test_names()
    {
        (string, string, string)[] catalog = [("XAuditActions", "Used", "x.used"), ("XAuditActions", "ByLiteral", "x.literal"), ("XAuditActions", "Orphan", "x.orphan")];

        Assert.Equal(["x.orphan"], Unreferenced(catalog, ["XAuditActions.Used", "\"x.literal\"", "YAuditActions.Orphan"]));
    }

    [Fact]
    public void Every_audit_action_of_the_catalog_is_named_by_a_test()
    {
        var tests = Sources("tests/Unit").Concat(Sources("tests/Integration")).Select(File.ReadAllText).ToList();

        Assert.NotEmpty(Catalog());
        Assert.Empty(Unreferenced(Catalog().Where(a => !NotEmittedYet.Contains(a.Name)), tests));
    }

    [Fact]
    public void An_exempt_action_is_not_emitted_by_any_code()
    {
        var sources = Sources("src").Where(f => !f.EndsWith("AuditActions.cs", StringComparison.Ordinal)).Select(File.ReadAllText).ToList();

        Assert.All(NotEmittedYet, name => Assert.DoesNotContain(sources, s => Regex.IsMatch(s, $@"\bIdentityAuditActions\s*\.\s*{name}\b")));
    }

    [Fact]
    public void The_settings_actions_are_the_ones_of_settings_md()
    {
        var document = File.ReadAllText(Path.Combine(RepoPaths.Root, "docs/modules/settings.md"));
        var documented = Regex.Matches(document, @"`(settings\.(?:changed|reset|[a-z_]+\.[a-z_]+))`").Select(m => m.Groups[1].Value).Distinct().Order();

        Assert.Equal(Catalog().Where(a => a.Class == "SettingsAuditActions").Select(a => a.Value).Order(), documented);
    }
}
