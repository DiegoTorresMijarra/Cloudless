using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0106 (ADR-0002, backup.md §6.14): isolation of the Backup module.</summary>
public class BackupRulesTests
{
    private static readonly string[] Frameworks = ["Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore"];
    private static readonly string[] AllowedOtherContracts =
        ["DeviceCloud.Identity.Contracts", "DeviceCloud.Authorization.Contracts", "DeviceCloud.Storage.Contracts",
         "DeviceCloud.Ingest.Contracts", "DeviceCloud.Audit.Contracts",
         "DeviceCloud.Approvals.Contracts"]; // The approvable operations of backup.md §17.2 implement its port.

    // Only Infrastructure reaches Settings (settings.md 4.3).
    private const string SettingsContracts = "DeviceCloud.Settings.Contracts";

    private static string[] References(string assembly) =>
        Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!).ToArray();

    private static IEnumerable<string> ModuleReferences(string assembly) =>
        References(assembly).Where(n => n.StartsWith("DeviceCloud.", StringComparison.Ordinal));

    [Theory]
    [InlineData("DeviceCloud.Backup.Domain")]
    [InlineData("DeviceCloud.Backup.Application")]
    [InlineData("DeviceCloud.Backup.Contracts")]
    public void Backup_Domain_Application_and_Contracts_reference_no_EF_Core_Npgsql_or_ASP_NET_Core(string assembly) =>
        Assert.DoesNotContain(References(assembly), n => Frameworks.Any(p => n.StartsWith(p, StringComparison.Ordinal)));

    [Fact]
    public void Backup_Infrastructure_does_use_EF_Core() =>
        Assert.Contains(References("DeviceCloud.Backup.Infrastructure"), n => n == "Microsoft.EntityFrameworkCore");

    [Fact]
    public void Backup_Infrastructure_references_only_its_own_module_and_Contracts_of_others()
    {
        var modules = ModuleReferences("DeviceCloud.Backup.Infrastructure").ToArray();
        Assert.Contains("DeviceCloud.Backup.Application", modules);
        Assert.All(modules, n => Assert.True(
            n.StartsWith("DeviceCloud.Backup.", StringComparison.Ordinal) || AllowedOtherContracts.Contains(n) || n == SettingsContracts,
            $"Backup.Infrastructure references {n}."));
    }

    [Fact]
    public void Backup_Application_references_only_Contracts_of_Identity_Authorization_Storage_Ingest_and_Audit()
    {
        var modules = ModuleReferences("DeviceCloud.Backup.Application").ToArray();
        Assert.Contains("DeviceCloud.Backup.Domain", modules);
        Assert.All(modules, n => Assert.True(
            n is "DeviceCloud.Backup.Domain" or "DeviceCloud.Backup.Contracts" || AllowedOtherContracts.Contains(n),
            $"Backup.Application references {n}."));
    }

    [Fact]
    public void Backup_project_files_reference_only_allowed_projects()
    {
        foreach (var layer in new[] { "Domain", "Application", "Contracts", "Infrastructure" })
        {
            var name = $"DeviceCloud.Backup.{layer}";
            var csproj = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), name + ".csproj", SearchOption.AllDirectories).Single();
            var refs = XDocument.Load(csproj).Descendants("ProjectReference")
                .Select(r => Path.GetFileNameWithoutExtension(((string)r.Attribute("Include")!).Replace('\\', '/'))).ToArray();
            Assert.All(refs, r => Assert.True(
                r.StartsWith("DeviceCloud.Backup.", StringComparison.Ordinal) || AllowedOtherContracts.Contains(r)
                    || (layer == "Infrastructure" && r == SettingsContracts),
                $"{name}.csproj references {r}."));
            if (layer is "Domain" or "Contracts") Assert.Empty(refs);
        }
    }

    [Fact]
    public void No_Ingest_project_references_Backup()
    {
        var projects = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "DeviceCloud.Ingest.*.csproj", SearchOption.AllDirectories).ToArray();
        Assert.NotEmpty(projects);
        foreach (var csproj in projects)
            Assert.DoesNotContain(XDocument.Load(csproj).Descendants("ProjectReference"),
                r => ((string)r.Attribute("Include")!).Contains("Backup", StringComparison.Ordinal));
        foreach (var asm in new[] { "DeviceCloud.Ingest.Application", "DeviceCloud.Ingest.Infrastructure", "DeviceCloud.Ingest.Contracts", "DeviceCloud.Ingest.Domain" })
            Assert.DoesNotContain(References(asm), n => n.StartsWith("DeviceCloud.Backup.", StringComparison.Ordinal));
    }

    private static IEnumerable<string> InfrastructureSources() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src/Server/Modules/Backup/DeviceCloud.Backup.Infrastructure"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [Fact]
    public void Backup_Infrastructure_reads_no_table_of_another_schema()
    {
        var sources = InfrastructureSources().ToArray();
        Assert.NotEmpty(sources);
        var other = new Regex(@"(FROM|JOIN|INTO|UPDATE|TABLE)\s+""?(storage|identity|ingest|authorization|audit|settings|replication|migration|approvals|notifications)""?\.""?\w",
            RegexOptions.IgnoreCase);
        foreach (var f in sources)
            Assert.DoesNotMatch(other, File.ReadAllText(f));
        // Guard: the module does write SQL against its own schema.
        Assert.Contains(sources, f => Regex.IsMatch(File.ReadAllText(f), @"(FROM|INTO|UPDATE|JOIN)\s+backup\."));
    }

    [Fact]
    public void Backup_has_no_transaction_spanning_modules()
    {
        // backup.md §6.14: no System.Transactions, no ambient transaction shared with another module's DbContext.
        foreach (var f in InfrastructureSources())
        {
            var text = File.ReadAllText(f);
            Assert.DoesNotContain("System.Transactions", text, StringComparison.Ordinal);
            Assert.DoesNotContain("TransactionScope", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Storage.Infrastructure", text, StringComparison.Ordinal);
        }
        Assert.DoesNotContain(References("DeviceCloud.Backup.Application"), n => n == "System.Transactions" || n == "System.Transactions.Local");
    }
}
