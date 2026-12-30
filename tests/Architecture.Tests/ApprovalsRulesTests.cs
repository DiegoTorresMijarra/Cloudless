using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issues 0269 and 0270 (ADR-0002, approvals.md): isolation of the Approvals module.</summary>
public class ApprovalsRulesTests
{
    private static readonly string[] Frameworks = ["Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore"];
    private static readonly string[] AllowedOtherContracts = ["DeviceCloud.Identity.Contracts", "DeviceCloud.Audit.Contracts"];

    private static string[] References(string assembly) =>
        Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!).ToArray();

    [Theory]
    [InlineData("DeviceCloud.Approvals.Domain")]
    [InlineData("DeviceCloud.Approvals.Application")]
    [InlineData("DeviceCloud.Approvals.Contracts")]
    public void Approvals_Domain_Application_and_Contracts_reference_no_EF_Core_Npgsql_or_ASP_NET_Core(string assembly) =>
        Assert.DoesNotContain(References(assembly), n => Frameworks.Any(p => n.StartsWith(p, StringComparison.Ordinal)));

    [Fact]
    public void Approvals_Domain_references_no_other_project()
    {
        var csproj = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "DeviceCloud.Approvals.Domain.csproj", SearchOption.AllDirectories).Single();
        Assert.Empty(XDocument.Load(csproj).Descendants("ProjectReference"));
    }

    private static bool Allowed(string name) => name.StartsWith("DeviceCloud.Approvals.", StringComparison.Ordinal) || AllowedOtherContracts.Contains(name);

    [Fact]
    public void Approvals_Infrastructure_does_use_EF_Core() =>
        Assert.Contains(References("DeviceCloud.Approvals.Infrastructure"), n => n == "Microsoft.EntityFrameworkCore");

    [Theory]
    [InlineData("DeviceCloud.Approvals.Application")]
    [InlineData("DeviceCloud.Approvals.Infrastructure")]
    public void Approvals_uses_only_Identity_and_Audit_Contracts_of_other_modules(string assembly)
    {
        var modules = References(assembly).Where(n => n.StartsWith("DeviceCloud.", StringComparison.Ordinal)).ToArray();
        Assert.Contains("DeviceCloud.Approvals.Domain", modules);
        Assert.All(modules, n => Assert.True(Allowed(n), $"{assembly} references {n}."));
    }

    [Fact]
    public void Approvals_project_files_reference_only_allowed_projects()
    {
        foreach (var layer in new[] { "Domain", "Application", "Contracts", "Infrastructure" })
        {
            var name = $"DeviceCloud.Approvals.{layer}";
            var csproj = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), name + ".csproj", SearchOption.AllDirectories).Single();
            var refs = XDocument.Load(csproj).Descendants("ProjectReference")
                .Select(r => Path.GetFileNameWithoutExtension(((string)r.Attribute("Include")!).Replace('\\', '/'))).ToArray();
            Assert.All(refs, r => Assert.True(Allowed(r), $"{name}.csproj references {r}."));
            if (layer is "Domain") Assert.Empty(refs);
            // IApprovalOperation and the facade take a CurrentPrincipal (approvals.md section 3.2): nothing else.
            if (layer is "Contracts") Assert.All(refs, r => Assert.Equal("DeviceCloud.Identity.Contracts", r));
        }
    }

    [Fact]
    public void Approvals_Infrastructure_reads_no_table_of_another_schema_and_shares_no_transaction()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src/Server/Modules/Approvals/DeviceCloud.Approvals.Infrastructure"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText).ToArray();
        var other = new Regex(@"(FROM|JOIN|INTO|UPDATE|TABLE)\s+""?(storage|identity|ingest|authorization|audit|settings|replication|migration|backup|notifications)""?\.""?\w",
            RegexOptions.IgnoreCase);
        Assert.All(sources, text =>
        {
            Assert.DoesNotMatch(other, text);
            Assert.DoesNotContain("System.Transactions", text, StringComparison.Ordinal);
            Assert.DoesNotContain("TransactionScope", text, StringComparison.Ordinal);
        });
        // Guard: the module does write SQL against its own schema.
        Assert.Contains(sources, text => Regex.IsMatch(text, @"(FROM|INTO|UPDATE|JOIN)\s+approvals\."));
    }
}
