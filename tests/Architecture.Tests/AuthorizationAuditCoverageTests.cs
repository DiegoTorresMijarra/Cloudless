using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Issue 0096 (ADR-0007, ADR-0017): the audit catalog of Authorization (authorization.md 8.2) and <c>AuthorizationAuditActions</c> cannot
/// drift apart. Every declared action is written by a use case or handler of Authorization.Application: an action nobody writes is a
/// promise of audit that is not kept. The check is proven first against synthetic faults (canary), so that a green run means something.
/// </summary>
public class AuthorizationAuditCoverageTests
{
    /// <summary>The declared actions: constant name to value.</summary>
    internal static IReadOnlyDictionary<string, string> Declared() =>
        Assembly.Load("DeviceCloud.Authorization.Contracts").GetType("DeviceCloud.Authorization.Contracts.AuthorizationAuditActions", throwOnError: true)!
            .GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

    /// <summary>The names whose neither <c>AuthorizationAuditActions.Name</c> nor literal value appears in any of the texts.</summary>
    internal static IReadOnlyList<string> Unreferenced(IReadOnlyDictionary<string, string> declared, IEnumerable<string> texts)
    {
        var all = texts.ToList();
        return declared.Where(d => !all.Any(t => Regex.IsMatch(t, $@"AuthorizationAuditActions\s*\.\s*{d.Key}\b") || t.Contains($"\"{d.Value}\"", StringComparison.Ordinal)))
            .Select(d => d.Key).Order().ToList();
    }

    private static IEnumerable<string> Sources(string relative) =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, relative), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText);

    // ---- canary: the check flags what it must ---------------------------------------------------------------------------------------

    [Fact]
    public void The_orphan_check_flags_a_declared_action_that_no_text_uses()
    {
        var declared = new Dictionary<string, string> { ["Used"] = "authorization.a.used", ["ByLiteral"] = "authorization.a.literal", ["Orphan"] = "authorization.a.orphan" };

        var orphans = Unreferenced(declared, ["audit.Record(AuthorizationAuditActions.Used);", "Assert.Equal(\"authorization.a.literal\", e.Action);", "AuthorizationAuditActions.UsedAgain"]);

        Assert.Equal(["Orphan"], orphans);
    }

    [Fact]
    public void The_orphan_check_does_not_accept_a_longer_constant_name_as_a_use()
    {
        var orphans = Unreferenced(new Dictionary<string, string> { ["Ace"] = "authorization.a.ace" }, ["AuthorizationAuditActions.AceSet"]);

        Assert.Equal(["Ace"], orphans);
    }

    [Fact]
    public void The_orphan_check_does_not_accept_the_use_of_another_catalog()
    {
        var orphans = Unreferenced(new Dictionary<string, string> { ["AccessDenied"] = "authorization.access.denied" }, ["StorageAuditActions.AccessDenied"]);

        Assert.Equal(["AccessDenied"], orphans);
    }

    // ---- the checks on the real code -----------------------------------------------------------------------------------------------

    [Fact]
    public void Authorization_declares_actions_with_unique_values_in_the_catalog_format()
    {
        var declared = Declared();

        Assert.True(declared.Count >= 15, "AuthorizationAuditActions looks empty; the reflection found " + declared.Count);
        Assert.Equal(declared.Count, declared.Values.Distinct().Count());
        Assert.All(declared.Values, v => Assert.Matches(@"^authorization\.[a-z_]+\.[a-z_]+$", v));
    }

    [Fact]
    public void Every_declared_audit_action_is_written_by_an_Authorization_use_case_or_handler()
    {
        var orphans = Unreferenced(Declared(), Sources("src/Server/Modules/Authorization/DeviceCloud.Authorization.Application"));

        Assert.True(orphans.Count == 0, "Declared in AuthorizationAuditActions but never written by Authorization.Application: " + string.Join(", ", orphans));
    }
}
