using ArchUnitNET.Loader;
using Xunit;
using Arch = ArchUnitNET.Domain.Architecture;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Canary tests: prove the rules can fail. Each rule must be violated by its own canary type and by no
/// type named Allowed*.
/// </summary>
public class CanaryTests
{
    private const string Prefix = @"DeviceCloud\.Canaries\.";

    private static readonly Lazy<Arch> Canaries = new(() =>
        new ArchLoader().LoadAssemblies(typeof(CanaryAnchor).Assembly).Build());

    /// <summary>Rule name -> canary types that must be reported for it.</summary>
    private static readonly Dictionary<string, string[]> Expected = new()
    {
        ["Domain does not depend on Application, Infrastructure or Contracts of its module"] = ["DomainUsesApplication"],
        ["Domain does not depend on web or persistence frameworks"] = ["DomainUsesAspNet"],
        ["Application does not depend on Infrastructure"] = ["ApplicationUsesInfrastructure"],
        ["Application does not depend on web or persistence frameworks"] = ["ApplicationUsesAspNet"],
        ["Contracts do not depend on module internals"] = ["ContractsUseDomain"],
        ["Modules do not depend on adapters, inbound projects or Host"] = ["UsesAdapter"],
        ["Ingest depends only on Contracts of other modules"] = ["IngestUsesStorageDomain"],
        ["Storage depends only on Contracts of other modules"] = ["StorageHandlerUsesIdentityApplication"],
        ["Backup depends only on Contracts of other modules"] = ["BackupUsesStorageApplication", "BackupApplicationUsesStorageInfrastructure"],
        ["Ingest does not depend on Backup"] = ["IngestUsesBackupContracts"],
        ["Backup.Application references only Contracts of Identity, Authorization, Storage, Ingest and Audit"] = ["BackupApplicationUsesReplicationContracts"],
        ["Inbound adapters do not depend on Domain or Infrastructure of any module"] = ["ApiUsesDomain"],
        ["Inbound adapters do not depend on outbound adapters or Host"] = ["UploadUsesAdapter"],
        ["Outbound adapters do not depend on inbound projects, Host or Infrastructure"] = ["S3UsesInfrastructure"],
        ["Adapters.BlobStore depend only on the Storage module"] = ["FsUsesOtherModule"],
        ["Shared Contracts and Client do not depend on server code"] = ["SharedUsesDomain"],
        ["The MCP adapter does not use persistence, blob stores or repositories"] = ["McpUsesDbContext", "McpUsesBlobStore", "McpUsesRepository"],
        ["PC agent depends only on Client and Contracts"] = ["AgentUsesApplication"],
        ["Agent Core does not depend on platform or state adapters"] =
            ["CoreUsesWindowsAdapter", "CoreUsesLinuxAdapter", "CoreUsesSqliteState", "CoreUsesSqliteLibrary", "CoreUsesDpapi"],
        ["Agent Core does not use Windows APIs"] = ["CoreUsesRegistry", "CoreUsesWinRt"],
        ["Agent Core does not access the file system outside the adapters"] = ["CoreUsesFile", "CoreUsesDirectoryInAsyncLambda"],
        ["Agent Windows adapters do not depend on Linux adapters"] = ["WindowsUsesLinux"],
        ["Agent Linux adapters do not depend on Windows adapters"] = ["LinuxUsesWindows"],
        ["Agent file globbing is used only by Backup.Filters"] = ["CoreUsesGlobbing"],
        ["Agent file globbing never reads directories"] = ["FiltersWrapDirectory", "FiltersExecuteMatcher"],
    };

    public static IEnumerable<object[]> RuleNames() =>
        TypeDependencyRules.Build(Prefix).Select(r => new object[] { r.Name });

    [Theory]
    [MemberData(nameof(RuleNames))]
    public void Rule_is_violated_by_its_canary_and_only_by_it(string ruleName)
    {
        var rule = TypeDependencyRules.Build(Prefix).Single(r => r.Name == ruleName).Rule;
        var failures = rule.Evaluate(Canaries.Value).Where(r => !r.Passed).Select(r => r.Description).ToArray();

        if (!Expected.TryGetValue(ruleName, out var canaries))
        {
            // Only the per-module "depends only on Contracts" family may lack a dedicated canary (same construction).
            Assert.Matches(@"depends only on Contracts of other modules$|^Adapters\.\w+ depend only on the \w+ module$", ruleName);
            return;
        }

        Assert.NotEmpty(failures);
        foreach (var canary in canaries)
            Assert.Contains(failures, f => f.Contains(canary, StringComparison.Ordinal));
        Assert.DoesNotContain(failures, f => f.Contains("Allowed", StringComparison.Ordinal));
    }

    [Fact]
    public void Project_graph_canaries_are_rejected_and_legal_edges_pass()
    {
        (string From, string To)[] illegal =
        [
            ("DeviceCloud.Storage.Domain", "DeviceCloud.Storage.Infrastructure"),
            ("DeviceCloud.Storage.Application", "DeviceCloud.Storage.Infrastructure"),
            ("DeviceCloud.Ingest.Application", "DeviceCloud.Storage.Domain"),
            ("DeviceCloud.Ingest.Infrastructure", "DeviceCloud.Storage.Application"),
            ("DeviceCloud.Storage.Contracts", "DeviceCloud.Storage.Domain"),
            ("DeviceCloud.Storage.Application", "DeviceCloud.Adapters.BlobStore.S3"),
            ("DeviceCloud.Api", "DeviceCloud.Storage.Domain"),
            ("DeviceCloud.Api", "DeviceCloud.Storage.Infrastructure"),
            ("DeviceCloud.Jobs", "DeviceCloud.Adapters.BlobStore.S3"),
            ("DeviceCloud.Adapters.BlobStore.S3", "DeviceCloud.Storage.Infrastructure"),
            ("DeviceCloud.Adapters.BlobStore.S3", "DeviceCloud.Backup.Application"),
            ("DeviceCloud.Agent.Pc", "DeviceCloud.Storage.Application"),
            ("DeviceCloud.Contracts", "DeviceCloud.Storage.Domain"),
            ("DeviceCloud.Storage.Application", "DeviceCloud.Host"),
            ("DeviceCloud.Storage.Application", "DeviceCloud.Identity.Application"),
            ("DeviceCloud.Storage.Infrastructure", "DeviceCloud.Identity.Domain"),
            ("DeviceCloud.Backup.Application", "DeviceCloud.Storage.Infrastructure"),
            ("DeviceCloud.Agent.Pc.Core", "DeviceCloud.Agent.Pc.Platform.Linux"),
            ("DeviceCloud.Agent.Pc.Core", "DeviceCloud.Agent.Pc.Platform.Windows"),
            ("DeviceCloud.Agent.Pc.Core", "DeviceCloud.Agent.Pc.State.Sqlite"),
            ("DeviceCloud.Agent.Pc.Core", "DeviceCloud.Agent.Pc"),
            ("DeviceCloud.Agent.Pc.Platform.Windows", "DeviceCloud.Agent.Pc.Platform.Linux"),
            ("DeviceCloud.Agent.Pc.Platform.Linux", "DeviceCloud.Agent.Pc.Platform.Windows"),
            ("DeviceCloud.Agent.Pc.State.Sqlite", "DeviceCloud.Agent.Pc.Platform.Linux"),
            ("DeviceCloud.Agent.Pc.Core", "DeviceCloud.Backup.Contracts"),
            ("DeviceCloud.Agent.Pc.Platform.Linux", "DeviceCloud.Storage.Contracts"),
            ("DeviceCloud.Client", "DeviceCloud.Backup.Contracts"),
            ("DeviceCloud.Client", "DeviceCloud.Agent.Pc.Core"),
            ("DeviceCloud.Contracts", "DeviceCloud.Client"),
        ];
        (string From, string To)[] legal =
        [
            ("DeviceCloud.Storage.Application", "DeviceCloud.Storage.Domain"),
            ("DeviceCloud.Storage.Application", "DeviceCloud.Storage.Contracts"),
            ("DeviceCloud.Storage.Infrastructure", "DeviceCloud.Storage.Application"),
            ("DeviceCloud.Ingest.Application", "DeviceCloud.Storage.Contracts"),
            ("DeviceCloud.Storage.Application", "DeviceCloud.Identity.Contracts"),
            ("DeviceCloud.Storage.Infrastructure", "DeviceCloud.Identity.Contracts"),
            ("DeviceCloud.Api", "DeviceCloud.Storage.Application"),
            ("DeviceCloud.Api", "DeviceCloud.Storage.Contracts"),
            ("DeviceCloud.Adapters.BlobStore.S3", "DeviceCloud.Storage.Application"),
            ("DeviceCloud.Adapters.BlobStore.S3", "DeviceCloud.Storage.Domain"),
            ("DeviceCloud.Agent.Pc", "DeviceCloud.Client"),
            ("DeviceCloud.Client", "DeviceCloud.Contracts"),
            ("DeviceCloud.Host", "DeviceCloud.Storage.Infrastructure"),
            ("DeviceCloud.Agent.Pc.Core", "DeviceCloud.Client"),
            ("DeviceCloud.Agent.Pc.Core", "DeviceCloud.Contracts"),
            ("DeviceCloud.Agent.Pc.State.Sqlite", "DeviceCloud.Agent.Pc.Core"),
            ("DeviceCloud.Agent.Pc.Platform.Windows", "DeviceCloud.Agent.Pc.Core"),
            ("DeviceCloud.Agent.Pc.Platform.Linux", "DeviceCloud.Agent.Pc.Core"),
            ("DeviceCloud.Agent.Pc", "DeviceCloud.Agent.Pc.Core"),
            ("DeviceCloud.Agent.Pc", "DeviceCloud.Agent.Pc.State.Sqlite"),
            ("DeviceCloud.Agent.Pc", "DeviceCloud.Agent.Pc.Platform.Windows"),
            ("DeviceCloud.Agent.Pc", "DeviceCloud.Agent.Pc.Platform.Linux"),
        ];

        foreach (var edge in illegal)
            Assert.NotEmpty(ProjectDependencyRules.Violations([edge]));
        foreach (var edge in legal)
            Assert.Empty(ProjectDependencyRules.Violations([edge]));
    }
}
