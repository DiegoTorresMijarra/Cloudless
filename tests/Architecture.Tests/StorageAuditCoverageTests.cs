using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Issue 0071 (ADR-0007, ADR-0017): the audit catalog of Storage (storage.md 7.2) and <c>StorageAuditActions</c> cannot drift apart.
/// Every declared action is written by a use case, is pinned by at least one test and is documented; every documented action is
/// declared or explicitly deferred to a later epic.
/// </summary>
public class StorageAuditCoverageTests
{
    /// <summary>Documented in 7.2 but owned by a later epic: it is declared when its issue lands (0102, E4) and must then leave this list.</summary>
    private static readonly string[] DeferredToLaterEpics = ["storage.quota.reservations_expired"];

    private static readonly Regex DocumentedAction = new(@"`(storage\.[a-z_]+\.[a-z_]+)`", RegexOptions.Compiled);

    /// <summary>The declared actions: constant name to value.</summary>
    internal static IReadOnlyDictionary<string, string> Declared() =>
        Assembly.Load("DeviceCloud.Storage.Contracts").GetType("DeviceCloud.Storage.Contracts.StorageAuditActions", throwOnError: true)!
            .GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

    /// <summary>The names whose neither <c>StorageAuditActions.Name</c> nor literal value appears in any of the texts.</summary>
    internal static IReadOnlyList<string> Unreferenced(IReadOnlyDictionary<string, string> declared, IEnumerable<string> texts)
    {
        var all = texts.ToList();
        return declared.Where(d => !all.Any(t => Regex.IsMatch(t, $@"StorageAuditActions\s*\.\s*{d.Key}\b") || t.Contains($"\"{d.Value}\"", StringComparison.Ordinal)))
            .Select(d => d.Key).Order().ToList();
    }

    internal static IReadOnlyList<string> DocumentedActions(string markdown)
    {
        var start = markdown.IndexOf("### 7.2 Catálogo de auditoría de E2", StringComparison.Ordinal);
        Assert.True(start >= 0, "Section 7.2 not found in storage.md");
        var end = markdown.IndexOf("\n## ", start, StringComparison.Ordinal);
        return DocumentedAction.Matches(markdown[start..end]).Select(m => m.Groups[1].Value).Distinct().Order().ToList();
    }

    private static IEnumerable<string> Sources(string relative) =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, relative), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText);

    // ---- the checks, proven first against synthetic faults so that a passing run on the real code means something ----------------

    [Fact]
    public void The_orphan_check_flags_a_declared_action_that_no_text_uses()
    {
        var declared = new Dictionary<string, string> { ["Used"] = "storage.a.used", ["ByLiteral"] = "storage.a.literal", ["Orphan"] = "storage.a.orphan" };

        var orphans = Unreferenced(declared, ["audit.Record(StorageAuditActions.Used);", "Assert.Equal(\"storage.a.literal\", e.Action);", "StorageAuditActions.UsedAgain"]);

        Assert.Equal(["Orphan"], orphans);
    }

    [Fact]
    public void The_orphan_check_does_not_accept_a_longer_constant_name_as_a_use()
    {
        var orphans = Unreferenced(new Dictionary<string, string> { ["Node"] = "storage.a.node" }, ["StorageAuditActions.NodeCreated"]);

        Assert.Equal(["Node"], orphans);
    }

    [Fact]
    public void The_documentation_reader_finds_the_actions_of_section_7_2_only()
    {
        const string md = "`storage.out.side`\n### 7.2 Catálogo de auditoría de E2\n| `storage.a.one` / `storage.a.two` | x |\n| `storage.a.one` |\n## 8. Ajustes\n`storage.after.it`";

        Assert.Equal(["storage.a.one", "storage.a.two"], DocumentedActions(md));
    }

    // ---- the checks on the real code ---------------------------------------------------------------------------------------------

    [Fact]
    public void Storage_declares_actions_with_unique_values_in_the_catalog_format()
    {
        var declared = Declared();

        Assert.True(declared.Count >= 30, "StorageAuditActions looks empty; the reflection found " + declared.Count);
        Assert.Equal(declared.Count, declared.Values.Distinct().Count());
        Assert.All(declared.Values, v => Assert.Matches(@"^storage\.[a-z_]+\.[a-z_]+$", v));
    }

    [Fact]
    public void Every_declared_audit_action_is_written_by_a_Storage_use_case()
    {
        var orphans = Unreferenced(Declared(), Sources("src/Server/Modules/Storage/DeviceCloud.Storage.Application"));

        Assert.True(orphans.Count == 0, "Declared in StorageAuditActions but never written by a use case of Storage.Application: " + string.Join(", ", orphans));
    }

    [Fact]
    public void Every_declared_audit_action_is_pinned_by_a_test()
    {
        var orphans = Unreferenced(Declared(), Sources("tests/Unit").Concat(Sources("tests/Integration")));

        Assert.True(orphans.Count == 0, "Declared in StorageAuditActions but asserted by no Unit or Integration test: " + string.Join(", ", orphans));
    }

    [Fact]
    public void The_declared_actions_and_the_catalog_of_storage_md_7_2_are_the_same_set()
    {
        var documented = DocumentedActions(File.ReadAllText(Path.Combine(RepoPaths.Root, "docs/modules/storage.md")));
        var declared = Declared().Values.Order().ToList();

        Assert.True(documented.Count >= 30, "The catalog reader found only " + documented.Count);
        Assert.Empty(declared.Except(documented));
        Assert.Empty(documented.Except(declared).Except(DeferredToLaterEpics));
        // A deferred action that gets declared must leave the deferral list, so that the exception cannot rot.
        Assert.Empty(DeferredToLaterEpics.Intersect(declared));
        Assert.Subset(documented.ToHashSet(), DeferredToLaterEpics.ToHashSet());
    }
}
