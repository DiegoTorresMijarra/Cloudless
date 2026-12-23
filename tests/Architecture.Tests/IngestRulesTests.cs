using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0107 (ADR-0002, ingest.md 3 and 6.6): isolation of the Ingest module.</summary>
public class IngestRulesTests
{
    private static readonly string[] Frameworks = ["Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore"];
    private static readonly string[] AllowedOtherContracts =
        ["DeviceCloud.Identity.Contracts", "DeviceCloud.Storage.Contracts", "DeviceCloud.Audit.Contracts"];
    // Only Infrastructure reaches Settings (settings.md 4.3).
    private const string SettingsContracts = "DeviceCloud.Settings.Contracts";

    private static string[] References(string assembly) =>
        Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!).ToArray();

    private static IEnumerable<string> ModuleReferences(string assembly) =>
        References(assembly).Where(n => n.StartsWith("DeviceCloud.", StringComparison.Ordinal));

    [Theory]
    [InlineData("DeviceCloud.Ingest.Domain")]
    [InlineData("DeviceCloud.Ingest.Application")]
    [InlineData("DeviceCloud.Ingest.Contracts")]
    public void Ingest_Domain_Application_and_Contracts_reference_no_EF_Core_Npgsql_or_ASP_NET_Core(string assembly) =>
        Assert.DoesNotContain(References(assembly), n => Frameworks.Any(p => n.StartsWith(p, StringComparison.Ordinal)));

    [Fact]
    public void Ingest_Infrastructure_does_use_EF_Core() =>
        Assert.Contains(References("DeviceCloud.Ingest.Infrastructure"), n => n == "Microsoft.EntityFrameworkCore");

    [Fact]
    public void Ingest_Application_references_only_Contracts_of_Identity_Storage_and_Audit()
    {
        var modules = ModuleReferences("DeviceCloud.Ingest.Application").ToArray();
        Assert.Contains("DeviceCloud.Ingest.Domain", modules);
        Assert.All(modules, n => Assert.True(
            n is "DeviceCloud.Ingest.Domain" or "DeviceCloud.Ingest.Contracts" || AllowedOtherContracts.Contains(n),
            $"Ingest.Application references {n}."));
    }

    [Fact]
    public void Ingest_Infrastructure_references_only_its_own_module_and_Contracts_of_others()
    {
        var modules = ModuleReferences("DeviceCloud.Ingest.Infrastructure").ToArray();
        Assert.Contains("DeviceCloud.Ingest.Application", modules);
        Assert.All(modules, n => Assert.True(
            n.StartsWith("DeviceCloud.Ingest.", StringComparison.Ordinal) || AllowedOtherContracts.Contains(n) || n == SettingsContracts,
            $"Ingest.Infrastructure references {n}."));
    }

    [Fact]
    public void Ingest_never_references_Backup_in_assemblies_or_project_files()
    {
        foreach (var asm in new[] { "DeviceCloud.Ingest.Application", "DeviceCloud.Ingest.Infrastructure", "DeviceCloud.Ingest.Contracts", "DeviceCloud.Ingest.Domain" })
            Assert.DoesNotContain(References(asm), n => n.StartsWith("DeviceCloud.Backup.", StringComparison.Ordinal));
        foreach (var layer in new[] { "Domain", "Application", "Contracts", "Infrastructure" })
        {
            var name = $"DeviceCloud.Ingest.{layer}";
            var csproj = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), name + ".csproj", SearchOption.AllDirectories).Single();
            var refs = XDocument.Load(csproj).Descendants("ProjectReference")
                .Select(r => Path.GetFileNameWithoutExtension(((string)r.Attribute("Include")!).Replace('\\', '/'))).ToArray();
            Assert.All(refs, r => Assert.True(
                r.StartsWith("DeviceCloud.Ingest.", StringComparison.Ordinal) || AllowedOtherContracts.Contains(r)
                    || (layer == "Infrastructure" && r == SettingsContracts),
                $"{name}.csproj references {r}."));
            if (layer is "Domain" or "Contracts") Assert.Empty(refs);
        }
    }

    private static IEnumerable<string> InfrastructureSources() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src/Server/Modules/Ingest/DeviceCloud.Ingest.Infrastructure"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static readonly Regex OtherSchema = new(
        @"(FROM|JOIN|INTO|UPDATE|TABLE)\s+""?(storage|identity|backup|authorization|audit|settings|replication|migration|approvals|notifications)""?\.""?\w",
        RegexOptions.IgnoreCase);

    [Fact]
    public void Ingest_Infrastructure_reads_no_table_of_another_schema()
    {
        var sources = InfrastructureSources().ToArray();
        Assert.NotEmpty(sources);
        foreach (var f in sources)
            Assert.DoesNotMatch(OtherSchema, File.ReadAllText(f));
        // Guard: the module does write SQL against its own schema.
        Assert.Contains(sources, f => Regex.IsMatch(File.ReadAllText(f), @"(FROM|INTO|UPDATE|JOIN)\s+ingest\."));
    }

    [Fact]
    public void The_schema_rule_detects_a_read_of_another_schema()
    {
        Assert.Matches(OtherSchema, "SELECT 1 FROM backup.backup_runs");
        Assert.Matches(OtherSchema, "UPDATE \"storage\".\"blobs\" SET x = 1");
        Assert.DoesNotMatch(OtherSchema, "SELECT 1 FROM ingest.uploads");
    }

    [Fact]
    public void Ingest_has_no_transaction_spanning_modules()
    {
        foreach (var f in InfrastructureSources())
        {
            var text = File.ReadAllText(f);
            Assert.DoesNotContain("System.Transactions", text, StringComparison.Ordinal);
            Assert.DoesNotContain("TransactionScope", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Storage.Infrastructure", text, StringComparison.Ordinal);
        }
        Assert.DoesNotContain(References("DeviceCloud.Ingest.Application"), n => n == "System.Transactions" || n == "System.Transactions.Local");
    }
}
